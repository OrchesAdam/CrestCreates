using CrestCreates.Agent.Orchestration;
using CrestCreates.Platform.Agent.Contracts;

namespace CrestCreates.Platform.Agent.Runtime;

internal static class AgentChatMapper
{
    public static AgentChatSessionDto ToDto(AgentChatSessionRecord session, int messageCount) => new()
    {
        Id = session.Id,
        Title = session.Title,
        AgentId = session.AgentId,
        Status = Status(session.Status),
        CurrentRunId = session.CurrentRunId,
        MessageCount = messageCount,
        CreatedAt = session.CreatedAt,
        UpdatedAt = session.UpdatedAt
    };

    public static AgentChatMessageDto ToDto(AgentChatMessageRecord message) => new()
    {
        Id = message.Id,
        Role = Role(message.Role),
        Content = message.Content,
        ToolName = message.ToolName,
        RunId = message.RunId,
        CreatedAt = message.CreatedAt
    };

    public static AgentChatRunDto ToDto(AgentRunSnapshot run) => new()
    {
        RunId = run.Owner.RunId,
        Status = Status(run),
        Task = run.Task,
        ResultCode = run.Result?.Code,
        OutputId = run.Result?.Output?.Id,
        RemainingModelTokens = run.RemainingBudget.ModelTokens,
        RemainingToolCalls = run.RemainingBudget.ToolCalls
    };

    public static AgentChatApprovalDto ToDto(AgentChatApprovalRecord approval) => new()
    {
        ApprovalId = approval.Id,
        SessionId = approval.SessionId,
        RunId = approval.RunId,
        Title = approval.Title,
        Summary = approval.Summary,
        ToolName = approval.ToolName,
        ArgumentsJson = approval.Arguments?.GetRawText(),
        Status = Status(approval.Status),
        RequesterId = approval.RequesterId,
        DecidedBy = approval.DecidedBy,
        Comment = approval.Comment,
        CreatedAt = approval.CreatedAt,
        DecidedAt = approval.DecidedAt
    };

    public static string Status(AgentChatSessionStatus status) => status switch
    {
        AgentChatSessionStatus.Active => "active",
        AgentChatSessionStatus.Running => "running",
        AgentChatSessionStatus.WaitingApproval => "waiting-approval",
        AgentChatSessionStatus.Completed => "completed",
        AgentChatSessionStatus.Failed => "failed",
        AgentChatSessionStatus.Cancelled => "cancelled",
        _ => "unknown"
    };

    public static string Status(AgentChatApprovalStatus status) => status switch
    {
        AgentChatApprovalStatus.Pending => "pending",
        AgentChatApprovalStatus.Approved => "approved",
        AgentChatApprovalStatus.Rejected => "rejected",
        AgentChatApprovalStatus.Cancelled => "cancelled",
        _ => "unknown"
    };

    public static string Status(AgentRunSnapshot run) => run.Result is { } result
        ? result.Kind switch
        {
            AgentResultKind.Returned => "returned",
            AgentResultKind.Failed => "failed",
            _ => "cancelled"
        }
        : run.Wait is not null
            ? "waiting-approval"
            : "running";

    public static string Role(AgentChatMessageRole role) => role switch
    {
        AgentChatMessageRole.User => "user",
        AgentChatMessageRole.Assistant => "assistant",
        AgentChatMessageRole.Tool => "tool",
        _ => "system"
    };
}
