using CrestCreates.Agent.Orchestration;

namespace CrestCreates.Platform.Agent.Runtime;

/// <summary>
/// Host hook for session memory (minimal Agent.Memory integration). Recall runs once per turn
/// before the run starts and the returned lines are recorded as a system message; remember runs
/// once when the run finishes. Implementations must not throw the turn on failures — the runtime
/// already isolates exceptions — and should be idempotent per run for crash replay.
/// </summary>
public interface IAgentChatMemory
{
    ValueTask<IReadOnlyList<string>> RecallAsync(
        AgentChatSessionRecord session, string task, CancellationToken cancellationToken);

    ValueTask RememberAsync(
        AgentChatSessionRecord session,
        Guid runId,
        AgentRunResult result,
        IReadOnlyList<AgentChatMessageRecord> messages,
        CancellationToken cancellationToken);
}

public sealed class NoopAgentChatMemory : IAgentChatMemory
{
    public ValueTask<IReadOnlyList<string>> RecallAsync(
        AgentChatSessionRecord session, string task, CancellationToken cancellationToken)
        => ValueTask.FromResult<IReadOnlyList<string>>(Array.Empty<string>());

    public ValueTask RememberAsync(
        AgentChatSessionRecord session,
        Guid runId,
        AgentRunResult result,
        IReadOnlyList<AgentChatMessageRecord> messages,
        CancellationToken cancellationToken)
        => ValueTask.CompletedTask;
}

/// <summary>
/// Host hook for agent action evidence (Accountability). The turn driver reports every tool
/// execution — including the synthetic rejection observation when a human rejected the run — so
/// the host can materialize durable audit records with the session/run/approval identities.
/// </summary>
public interface IAgentChatAccountability
{
    ValueTask OnToolExecutedAsync(
        AgentChatSessionRecord session,
        Guid runId,
        int round,
        AgentToolSelection selection,
        AgentToolObservation observation,
        Guid? approvalId,
        CancellationToken cancellationToken);
}

public sealed class NoopAgentChatAccountability : IAgentChatAccountability
{
    public ValueTask OnToolExecutedAsync(
        AgentChatSessionRecord session,
        Guid runId,
        int round,
        AgentToolSelection selection,
        AgentToolObservation observation,
        Guid? approvalId,
        CancellationToken cancellationToken)
        => ValueTask.CompletedTask;
}
