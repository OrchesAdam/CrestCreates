using System.Text;
using System.Text.Json;
using CrestCreates.Agent.Orchestration;
using CrestCreates.Platform.Agent.Contracts;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CrestCreates.Platform.Agent.Runtime;

/// <summary>
/// Resumable turn driver. Mirrors <see cref="AgentReActRunner"/> receipt semantics (deterministic
/// operation IDs, receipt replay) but suspends the run through
/// <see cref="AgentRunCoordinator.WaitForEventAsync"/> when the host policy requires human
/// approval, and continues from the same round after <see cref="AgentRunCoordinator.ResumeAsync"/>.
/// </summary>
internal sealed class AgentChatTurnRunner(
    AgentRunCoordinator coordinator,
    IAgentChatStore store,
    IAgentChatModel model,
    IAgentRunToolExecutor tools,
    IAgentChatApprovalPolicy approvalPolicy,
    IAgentChatApprovalObserver approvalObserver,
    IAgentChatMemory memory,
    IAgentChatAccountability accountability,
    AgentChatEventHub events,
    IOptions<AgentChatRuntimeOptions> optionsAccessor,
    TimeProvider clock,
    ILogger<AgentChatTurnRunner> logger) : IAgentChatTurnDriver
{
    private AgentChatRuntimeOptions Options => optionsAccessor.Value;

    public async Task DriveAsync(AgentChatSessionRecord session, AgentRunOwner owner, CancellationToken cancellationToken)
    {
        var runId = session.CurrentRunId
                    ?? throw new InvalidOperationException("The session has no run to drive.");
        var key = new AgentExecutionKey(session.TenantId, runId);
        var kernel = new AgentRunTurnKernel(coordinator);
        for (var round = 0; round < Options.MaxRounds; round++)
        {
            var snapshot = await coordinator.ReadRunAsync(key, owner, cancellationToken);
            if (snapshot.Result is not null || snapshot.Wait is not null)
            {
                // Finished runs are replayed as no-ops; waiting runs continue only from a decision.
                return;
            }

            var context = await coordinator.ReadContextAsync(key, owner, cancellationToken);
            var modelOperation = kernel.ResolveModel(snapshot, owner, round);
            var decision = modelOperation.Decision;
            if (decision is null)
            {
                decision = await ExecuteModelTurnAsync(key, owner, session, context, round, modelOperation, cancellationToken);
                if (decision is null)
                {
                    return;
                }
            }

            if (decision.Result is { } result)
            {
                await FinishAsync(key, owner, session, result, cancellationToken);
                return;
            }

            var selection = decision.Tool!;
            var toolOperation = kernel.ResolveTool(snapshot, owner, round);
            if (toolOperation.Observation is null)
            {
                var approval = await store.FindApprovalAsync(runId, round, cancellationToken);
                if (approval is { Status: AgentChatApprovalStatus.Pending })
                {
                    await MarkWaitingAsync(session, cancellationToken);
                    return;
                }

                if (approval is null)
                {
                    AgentChatApprovalRequest? request;
                    try
                    {
                        request = await approvalPolicy.EvaluateAsync(
                            new AgentChatApprovalEvaluation(session, runId, round, selection), cancellationToken);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception exception)
                    {
                        logger.LogWarning(exception,
                            "Agent approval policy failed for run {RunId} round {Round}.", runId, round + 1);
                        await FailAsync(key, owner, session, "ApprovalPolicyFailure", cancellationToken);
                        return;
                    }

                    if (request is not null)
                    {
                        await SuspendAsync(key, owner, session, round, selection, request, cancellationToken);
                        return;
                    }
                }

                context = await coordinator.ReadContextAsync(key, owner, cancellationToken);
                if (!await kernel.TryReserveToolCallAsync(
                        key, owner, toolOperation.OperationId, context, toolOperation.Receipt, cancellationToken))
                {
                    await FailAsync(key, owner, session, "ToolBudgetExhausted", cancellationToken);
                    return;
                }

                var observation = approval is { Status: AgentChatApprovalStatus.Rejected }
                    ? RejectionObservation(approval)
                    : await InvokeToolAsync(context, toolOperation.OperationId, selection, cancellationToken);
                observation = await kernel.CompleteToolCallAsync(
                    key, owner, toolOperation.OperationId, observation, cancellationToken);
                await AppendMessageAsync(session, AgentChatMessageRole.Tool,
                    Trim(SerializeObservation(observation), Options.MaxToolOutputLength),
                    runId, selection.Name, cancellationToken);
                await RecordToolEvidenceAsync(
                    session, key.RootRunId, round, selection, observation, approval?.Id, cancellationToken);
            }
        }

        await FailAsync(key, owner, session, "RoundLimitReached", cancellationToken);
    }

    private async Task<AgentModelDecision?> ExecuteModelTurnAsync(
        AgentExecutionKey key,
        AgentRunOwner owner,
        AgentChatSessionRecord session,
        AgentRunContext context,
        int round,
        AgentModelOperation modelOperation,
        CancellationToken cancellationToken)
    {
        var kernel = new AgentRunTurnKernel(coordinator);
        var allocation = await kernel.TryReserveModelTurnAsync(
            key, owner, modelOperation.OperationId, context, Options.MaxTokensPerRound, modelOperation.Receipt,
            cancellationToken);
        if (allocation is null)
        {
            await FailAsync(key, owner, session, "ModelBudgetExhausted", cancellationToken);
            return null;
        }

        AgentChatModelTurn turn;
        try
        {
            var messages = await store.ListMessagesAsync(session.Id, cancellationToken);
            turn = await model.ExecuteAsync(
                new AgentChatModelTurnRequest(context, session, round + 1, allocation.Value, messages), cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception,
                "Agent model turn failed for run {RunId} round {Round}.", owner.RunId, round + 1);
            await FailAsync(key, owner, session, "ModelExecutorFailure", cancellationToken);
            return null;
        }

        var decision = await kernel.CompleteModelTurnAsync(
            key, owner, modelOperation.OperationId, context, turn.UsedTokens, turn.Decision, cancellationToken);
        if (!string.IsNullOrWhiteSpace(turn.DisplayText))
        {
            await AppendMessageAsync(session, AgentChatMessageRole.Assistant,
                Trim(turn.DisplayText!, Options.MaxToolOutputLength), owner.RunId, null, cancellationToken);
        }

        return decision;
    }

    private async Task<AgentToolObservation> InvokeToolAsync(
        AgentRunContext context,
        Guid operationId,
        AgentToolSelection selection,
        CancellationToken cancellationToken)
    {
        try
        {
            return await tools.InvokeAsync(context, operationId, selection, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception,
                "Agent tool executor failed for run {RunId} tool {Tool}.", context.Owner.RunId, selection.Name);
            return new AgentToolObservation("TOOL_EXECUTOR_FAILURE", false,
                CreateJson(writer => writer.WriteString("error", "The tool executor failed.")));
        }
    }

    private async Task SuspendAsync(
        AgentExecutionKey key,
        AgentRunOwner owner,
        AgentChatSessionRecord session,
        int round,
        AgentToolSelection selection,
        AgentChatApprovalRequest request,
        CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var approval = new AgentChatApprovalRecord(
            Guid.NewGuid(), session.Id, key.RootRunId, session.TenantId, session.OwnerId, round,
            selection.Name, selection.Arguments?.Clone(), request.Title, request.Summary, Guid.NewGuid(),
            AgentChatApprovalStatus.Pending, null, null, now, null);
        await store.SaveApprovalAsync(approval, cancellationToken);
        try
        {
            await approvalObserver.OnApprovalCreatedAsync(approval, cancellationToken);
            await coordinator.WaitForEventAsync(key, owner,
                new AgentEventWait(approval.WaitId, new AgentEventSelector(
                    "agent-approval", "tool-approval", approval.Id.ToString("D"))), cancellationToken);
        }
        catch
        {
            await store.SaveApprovalAsync(
                approval with { Status = AgentChatApprovalStatus.Cancelled, DecidedAt = clock.GetUtcNow() },
                CancellationToken.None);
            throw;
        }

        await MarkWaitingAsync(session, cancellationToken);
        AgentChatEvents.PublishApproval(events, session.Id, AgentChatEventTypes.ApprovalRequired,
            AgentChatMapper.ToDto(approval), clock);
        await AppendMessageAsync(session, AgentChatMessageRole.System,
            $"工具 {approval.ToolName} 需要人工审批：{approval.Summary}",
            key.RootRunId, null, cancellationToken);
    }

    private async Task MarkWaitingAsync(AgentChatSessionRecord session, CancellationToken cancellationToken)
    {
        var latest = await store.GetSessionAsync(session.Id, cancellationToken) ?? session;
        var updated = latest with
        {
            Status = AgentChatSessionStatus.WaitingApproval,
            UpdatedAt = clock.GetUtcNow()
        };
        await store.UpdateSessionAsync(updated, cancellationToken);
        AgentChatEvents.PublishSession(events, session.Id,
            AgentChatMapper.ToDto(updated, (await store.ListMessagesAsync(session.Id, cancellationToken)).Count), clock);
    }

    private async Task FinishAsync(
        AgentExecutionKey key,
        AgentRunOwner owner,
        AgentChatSessionRecord session,
        AgentRunResult result,
        CancellationToken cancellationToken)
    {
        var stored = await coordinator.FinishAsync(key, owner, result, cancellationToken);
        var status = stored.Kind switch
        {
            AgentResultKind.Returned => AgentChatSessionStatus.Completed,
            AgentResultKind.Failed => AgentChatSessionStatus.Failed,
            _ => AgentChatSessionStatus.Cancelled
        };
        var latest = await store.GetSessionAsync(session.Id, cancellationToken) ?? session;
        var updated = latest with { Status = status, UpdatedAt = clock.GetUtcNow() };
        await store.UpdateSessionAsync(updated, cancellationToken);
        var runDto = AgentChatMapper.ToDto(await coordinator.ReadRunAsync(key, owner, cancellationToken));
        var eventType = status switch
        {
            AgentChatSessionStatus.Completed => AgentChatEventTypes.RunCompleted,
            AgentChatSessionStatus.Failed => AgentChatEventTypes.RunFailed,
            _ => AgentChatEventTypes.RunCancelled
        };
        AgentChatEvents.PublishRun(events, session.Id, eventType, runDto, clock);
        AgentChatEvents.PublishSession(events, session.Id,
            AgentChatMapper.ToDto(updated, (await store.ListMessagesAsync(session.Id, cancellationToken)).Count), clock);
        await RememberSessionAsync(session, key.RootRunId, result, cancellationToken);
    }

    private async Task RecordToolEvidenceAsync(
        AgentChatSessionRecord session,
        Guid runId,
        int round,
        AgentToolSelection selection,
        AgentToolObservation observation,
        Guid? approvalId,
        CancellationToken cancellationToken)
    {
        try
        {
            await accountability.OnToolExecutedAsync(
                session, runId, round, selection, observation, approvalId, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception,
                "Agent accountability hook failed for run {RunId} tool {Tool}.", runId, selection.Name);
        }
    }

    private async Task RememberSessionAsync(
        AgentChatSessionRecord session, Guid runId, AgentRunResult result, CancellationToken cancellationToken)
    {
        try
        {
            var messages = await store.ListMessagesAsync(session.Id, cancellationToken);
            await memory.RememberAsync(session, runId, result, messages, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Agent memory hook failed for run {RunId}.", runId);
        }
    }

    private Task FailAsync(
        AgentExecutionKey key,
        AgentRunOwner owner,
        AgentChatSessionRecord session,
        string code,
        CancellationToken cancellationToken)
        => FinishAsync(key, owner, session, new AgentRunResult(AgentResultKind.Failed, code), cancellationToken);

    private async Task AppendMessageAsync(
        AgentChatSessionRecord session,
        AgentChatMessageRole role,
        string content,
        Guid runId,
        string? toolName,
        CancellationToken cancellationToken)
    {
        var message = new AgentChatMessageRecord(Guid.NewGuid(), session.Id, session.TenantId, role, content,
            runId, toolName, clock.GetUtcNow());
        await store.AppendMessageAsync(message, cancellationToken);
        AgentChatEvents.PublishMessage(events, session.Id, AgentChatMapper.ToDto(message), clock);
    }

    private static AgentToolObservation RejectionObservation(AgentChatApprovalRecord approval)
        => new("ApprovalRejected", false, CreateJson(writer =>
        {
            writer.WriteString("approvalId", approval.Id);
            if (approval.DecidedBy is { } approver)
            {
                writer.WriteString("approver", approver);
            }

            if (approval.Comment is { } comment)
            {
                writer.WriteString("comment", comment);
            }
        }));

    private static string SerializeObservation(AgentToolObservation observation)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("code", observation.Code);
            writer.WriteBoolean("succeeded", observation.Succeeded);
            if (observation.StructuredOutput is { } output)
            {
                writer.WritePropertyName("output");
                output.WriteTo(writer);
            }

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static JsonElement CreateJson(Action<Utf8JsonWriter> write)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            write(writer);
            writer.WriteEndObject();
        }

        using var document = JsonDocument.Parse(stream.ToArray());
        return document.RootElement.Clone();
    }

    private static string Trim(string value, int maxLength)
        => value.Length <= maxLength ? value : value[..maxLength];
}
