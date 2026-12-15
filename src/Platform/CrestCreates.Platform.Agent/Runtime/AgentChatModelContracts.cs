using CrestCreates.Agent.Orchestration;

namespace CrestCreates.Platform.Agent.Runtime;

/// <summary>
/// One model turn. <see cref="AgentChatModelTurn.DisplayText"/> is the assistant-visible reply
/// recorded to the session (tool turns may carry an empty text); the decision drives the run.
/// </summary>
public sealed record AgentChatModelTurnRequest(
    AgentRunContext Context,
    AgentChatSessionRecord Session,
    int Round,
    long TokenLimit,
    IReadOnlyList<AgentChatMessageRecord> Messages);

public sealed record AgentChatModelTurn(
    long UsedTokens,
    AgentModelDecision Decision,
    string? DisplayText = null);

public interface IAgentChatModel
{
    ValueTask<AgentChatModelTurn> ExecuteAsync(
        AgentChatModelTurnRequest request, CancellationToken cancellationToken);
}

public interface IAgentChatTurnDriver
{
    Task DriveAsync(
        AgentChatSessionRecord session, AgentRunOwner owner, CancellationToken cancellationToken);
}

public sealed record AgentChatApprovalEvaluation(
    AgentChatSessionRecord Session,
    Guid RunId,
    int Round,
    AgentToolSelection Selection);

public sealed record AgentChatApprovalRequest(string Title, string Summary);

/// <summary>
/// Host risk policy: returns an approval request when the tool selection must be reviewed by a
/// human before execution; null lets the run execute the tool immediately.
/// </summary>
public interface IAgentChatApprovalPolicy
{
    ValueTask<AgentChatApprovalRequest?> EvaluateAsync(
        AgentChatApprovalEvaluation evaluation, CancellationToken cancellationToken);
}

/// <summary>
/// Host hook around approval lifecycle (for example, materializing a HumanTask). The approval
/// record identity is created by the runtime before <see cref="OnApprovalCreatedAsync"/> runs, so
/// external references can be correlated by approval ID.
/// </summary>
public interface IAgentChatApprovalObserver
{
    ValueTask OnApprovalCreatedAsync(AgentChatApprovalRecord approval, CancellationToken cancellationToken);

    ValueTask OnApprovalDecidedAsync(AgentChatApprovalRecord approval, CancellationToken cancellationToken);
}

public sealed class NeverAgentChatApprovalPolicy : IAgentChatApprovalPolicy
{
    public ValueTask<AgentChatApprovalRequest?> EvaluateAsync(
        AgentChatApprovalEvaluation evaluation, CancellationToken cancellationToken)
        => ValueTask.FromResult<AgentChatApprovalRequest?>(null);
}

public sealed class NoopAgentChatApprovalObserver : IAgentChatApprovalObserver
{
    public ValueTask OnApprovalCreatedAsync(AgentChatApprovalRecord approval, CancellationToken cancellationToken)
        => ValueTask.CompletedTask;

    public ValueTask OnApprovalDecidedAsync(AgentChatApprovalRecord approval, CancellationToken cancellationToken)
        => ValueTask.CompletedTask;
}
