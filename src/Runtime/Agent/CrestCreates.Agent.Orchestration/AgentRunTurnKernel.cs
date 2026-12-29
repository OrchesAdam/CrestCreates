using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;

namespace CrestCreates.Agent.Orchestration;

public readonly record struct AgentModelOperation(
    Guid OperationId,
    AgentBudgetReservation? Receipt,
    AgentModelDecision? Decision);

public readonly record struct AgentToolOperation(
    Guid OperationId,
    AgentBudgetReservation? Receipt,
    AgentToolObservation? Observation);

/// <summary>
/// Shared receipt, budget and operation-identity kernel for the non-suspending ReAct runner and
/// the resumable chat turn runner. Both drivers must use the same deterministic operation IDs,
/// receipt lookup and reconciliation rules so a run cannot diverge across the two entry points.
/// </summary>
public sealed class AgentRunTurnKernel(AgentRunCoordinator coordinator)
{
    public const byte ModelAction = 0;
    public const byte ToolAction = 1;

    public AgentModelOperation ResolveModel(AgentRunSnapshot snapshot, AgentRunOwner owner, int round)
    {
        var operationId = OperationId(owner, round, ModelAction);
        var receipt = ReadReceipt(snapshot, owner, operationId);
        return new(operationId, receipt, receipt?.ModelDecision);
    }

    public AgentToolOperation ResolveTool(AgentRunSnapshot snapshot, AgentRunOwner owner, int round)
    {
        var operationId = OperationId(owner, round, ToolAction);
        var receipt = ReadReceipt(snapshot, owner, operationId);
        return new(operationId, receipt, receipt?.ToolObservation);
    }

    public async ValueTask<long?> TryReserveModelTurnAsync(
        AgentExecutionKey key,
        AgentRunOwner owner,
        Guid operationId,
        AgentRunContext context,
        long maxTokensPerRound,
        AgentBudgetReservation? receipt,
        CancellationToken cancellationToken)
    {
        var allocation = Math.Min(maxTokensPerRound, context.RemainingBudget.ModelTokens);
        if (allocation <= 0 && receipt is null)
        {
            return null;
        }

        await ClaimAsync(key, owner, operationId, new AgentBudget(allocation, 0), receipt, cancellationToken)
            .ConfigureAwait(false);
        return allocation;
    }

    public async ValueTask<bool> TryReserveToolCallAsync(
        AgentExecutionKey key,
        AgentRunOwner owner,
        Guid operationId,
        AgentRunContext context,
        AgentBudgetReservation? receipt,
        CancellationToken cancellationToken)
    {
        if (context.RemainingBudget.ToolCalls <= 0 && receipt is null)
        {
            return false;
        }

        await ClaimAsync(key, owner, operationId, new AgentBudget(0, 1), receipt, cancellationToken)
            .ConfigureAwait(false);
        return true;
    }

    public async ValueTask<AgentModelDecision> CompleteModelTurnAsync(
        AgentExecutionKey key,
        AgentRunOwner owner,
        Guid operationId,
        AgentRunContext context,
        long usedTokens,
        AgentModelDecision decision,
        CancellationToken cancellationToken)
    {
        var normalized = CheckDecision(decision, context);
        await coordinator.ReconcileAsync(
                key,
                owner,
                operationId,
                new AgentModelTurnReconciliation(usedTokens, normalized),
                cancellationToken)
            .ConfigureAwait(false);
        return normalized;
    }

    public async ValueTask<AgentToolObservation> CompleteToolCallAsync(
        AgentExecutionKey key,
        AgentRunOwner owner,
        Guid operationId,
        AgentToolObservation observation,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(observation.Code);
        var normalized = observation with { StructuredOutput = observation.StructuredOutput?.Clone() };
        await coordinator.ReconcileAsync(
                key,
                owner,
                operationId,
                new AgentToolObservationReconciliation(normalized),
                cancellationToken)
            .ConfigureAwait(false);
        return normalized;
    }

    public static AgentBudgetReservation? ReadReceipt(
        AgentRunSnapshot snapshot,
        AgentRunOwner owner,
        Guid operation)
    {
        // Legacy receipts carry epoch 0 and must remain recoverable by the deterministic operation ID.
        return snapshot.Reservations.TryGetValue(operation, out var receipt) &&
               (receipt.OwnerEpoch == owner.Epoch || receipt.OwnerEpoch == 0)
            ? receipt
            : null;
    }

    public static AgentModelDecision CheckDecision(AgentModelDecision decision, AgentRunContext context)
    {
        if (decision is { Tool: null, Result.Kind: AgentResultKind.Returned or AgentResultKind.Failed })
        {
            return decision;
        }

        if (decision is not { Tool: { } tool, Result: null } || string.IsNullOrWhiteSpace(tool.Name) ||
            tool.Arguments is { ValueKind: not JsonValueKind.Object })
        {
            return new AgentModelDecision(null, new AgentRunResult(AgentResultKind.Failed, "InvalidModelDecision"));
        }

        if (!context.Tools.Contains(tool.Name, StringComparer.Ordinal))
        {
            return new AgentModelDecision(null, new AgentRunResult(AgentResultKind.Failed, "ToolNotGranted"));
        }

        return decision with { Tool = tool with { Arguments = tool.Arguments?.Clone() } };
    }

    public static Guid OperationId(AgentRunOwner owner, int round, byte action)
    {
        Span<byte> material = stackalloc byte[29];
        owner.RunId.TryWriteBytes(material);
        BinaryPrimitives.WriteInt64LittleEndian(material[16..], owner.Epoch);
        BinaryPrimitives.WriteInt32LittleEndian(material[24..], round);
        material[28] = action;
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(material, hash);
        return new Guid(hash[..16]);
    }

    private async ValueTask ClaimAsync(
        AgentExecutionKey key,
        AgentRunOwner owner,
        Guid operationId,
        AgentBudget budget,
        AgentBudgetReservation? receipt,
        CancellationToken cancellationToken)
    {
        if (receipt is not null ||
            !await coordinator.ReserveAsync(key, owner, operationId, budget, cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException(
                $"Agent operation {operationId:N} has no confirmed receipt and requires reconciliation.");
        }
    }
}
