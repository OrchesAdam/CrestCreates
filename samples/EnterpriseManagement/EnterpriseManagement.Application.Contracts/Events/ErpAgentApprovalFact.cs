namespace EnterpriseManagement.Application.Contracts.Events;

/// <summary>
/// Agent 高风险工具审批的决策事实：HumanTask 完成只承载审批身份，
/// 恢复运行与工具执行由 Outbox 消费者经框架审批服务收敛。
/// </summary>
public sealed class ErpAgentApprovalFact
{
    public string ApprovalId { get; init; } = string.Empty;
    public string ApproverId { get; init; } = string.Empty;
    public string Comment { get; init; } = string.Empty;
}
