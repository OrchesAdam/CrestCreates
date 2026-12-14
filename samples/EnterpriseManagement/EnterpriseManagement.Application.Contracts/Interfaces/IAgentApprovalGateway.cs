namespace EnterpriseManagement.Application.Contracts.Interfaces;

/// <summary>Approval-center projection of one agent tool approval (framework AgentChat approval record).</summary>
public sealed class AgentApprovalView
{
    public Guid ApprovalId { get; init; }

    /// <summary>pending | approved | rejected | cancelled</summary>
    public string Status { get; init; } = string.Empty;

    public string RequesterId { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string Summary { get; init; } = string.Empty;
    public string ToolName { get; init; } = string.Empty;

    /// <summary>审批请求的工具参数（JSON 文本，供审批人核对将要执行的具体内容）。</summary>
    public string ToolArguments { get; init; } = "{}";

    public Guid SessionId { get; init; }
    public Guid RunId { get; init; }
    public int Round { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
}

/// <summary>
/// Port from the ERP approval chain to the framework agent approval service. Implemented by the
/// host over IAgentChatStore / IAgentChatApprovalService so this assembly does not reference the
/// platform agent runtime. All calls happen inside the current tenant frame.
/// </summary>
public interface IAgentApprovalGateway
{
    Task<AgentApprovalView?> FindAsync(Guid approvalId, CancellationToken cancellationToken = default);

    Task DecideAsync(
        Guid approvalId, string deciderId, bool approved, string? comment,
        CancellationToken cancellationToken = default);
}
