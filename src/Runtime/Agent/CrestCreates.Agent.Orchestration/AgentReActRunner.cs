using System.Collections.Immutable;

namespace CrestCreates.Agent.Orchestration;

public sealed record AgentToolExchange(AgentToolSelection Selection, AgentToolObservation Observation);

public sealed record AgentModelTurnRequest(
    AgentRunContext Context, int Round, long TokenLimit, ImmutableArray<AgentToolExchange> PreviousExchanges);

public sealed record AgentModelTurnResponse(long UsedTokens, AgentModelDecision Decision);

public interface IAgentModelTurnExecutor
{
    ValueTask<AgentModelTurnResponse> ExecuteAsync(AgentModelTurnRequest request, CancellationToken cancellationToken);
}

public interface IAgentRunToolExecutor
{
    ValueTask<AgentToolObservation> InvokeAsync(
        AgentRunContext context, Guid operationId, AgentToolSelection selection, CancellationToken cancellationToken);
}

public sealed class AgentReActRunner(AgentRunCoordinator coordinator, TimeProvider clock)
{
    public async ValueTask<AgentRunResult> RunAsync(
        AgentExecutionKey key, AgentRunOwner owner, IAgentModelTurnExecutor model, IAgentRunToolExecutor tools,
        int maxRounds, long maxTokensPerRound, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxRounds);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxTokensPerRound);
        var initial = await coordinator.ReadRunStateAsync(key, owner, cancellationToken);
        if (initial.Result is { } previousResult)
        {
            return previousResult;
        }

        var context = await coordinator.ReadContextAsync(key, owner, cancellationToken);
        var remainingTime = context.Deadline - clock.GetUtcNow();
        if (remainingTime <= TimeSpan.Zero)
        {
            throw new TimeoutException("The agent run deadline elapsed.");
        }

        using var timeout = new CancellationTokenSource(remainingTime, clock);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        var kernel = new AgentRunTurnKernel(coordinator);
        var transcript = ImmutableArray.CreateBuilder<AgentToolExchange>();
        for (var index = 0; index < maxRounds; index++)
        {
            var token = stop.Token;
            context = await coordinator.ReadContextAsync(key, owner, token);
            var snapshot = await coordinator.ReadRunStateAsync(key, owner, token);
            var modelOperation = kernel.ResolveModel(snapshot, owner, index);
            var decision = modelOperation.Decision;
            if (decision is null)
            {
                var allocation = await kernel.TryReserveModelTurnAsync(
                    key, owner, modelOperation.OperationId, context, maxTokensPerRound, modelOperation.Receipt, token);
                if (allocation is null)
                {
                    return await coordinator.FinishAsync(key, owner, new(AgentResultKind.Failed, "ModelBudgetExhausted"), token);
                }

                var response = await model.ExecuteAsync(new(context, index + 1, allocation.Value, transcript.ToImmutable()), token);
                decision = await kernel.CompleteModelTurnAsync(
                    key, owner, modelOperation.OperationId, context, response.UsedTokens, response.Decision,
                    cancellationToken);
            }

            if (decision.Result is { } result)
            {
                return await coordinator.FinishAsync(key, owner, result, token);
            }

            var selection = decision.Tool!;
            var toolOperation = kernel.ResolveTool(snapshot, owner, index);
            var observation = toolOperation.Observation;
            if (observation is null)
            {
                context = await coordinator.ReadContextAsync(key, owner, token);
                if (!await kernel.TryReserveToolCallAsync(
                        key, owner, toolOperation.OperationId, context, toolOperation.Receipt, token))
                {
                    return await coordinator.FinishAsync(key, owner, new(AgentResultKind.Failed, "ToolBudgetExhausted"), token);
                }

                observation = await tools.InvokeAsync(context, toolOperation.OperationId, selection, token);
                observation = await kernel.CompleteToolCallAsync(
                    key, owner, toolOperation.OperationId, observation, cancellationToken);
            }

            transcript.Add(new(selection, observation));
        }

        return await coordinator.FinishAsync(key, owner, new(AgentResultKind.Failed, "RoundLimitReached"), stop.Token);
    }
}
