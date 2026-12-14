namespace EnterpriseManagement.Application.Contracts.Events;

/// <summary>OA 通用审批决策事实：单据类型（leave|expense）与身份随 HumanTask 完成结果传递。</summary>
public sealed class OaApprovalDecisionFact
{
    public string DocumentType { get; init; } = string.Empty;
    public string DocumentId { get; init; } = string.Empty;
    public string ApproverId { get; init; } = string.Empty;
    public string Comment { get; init; } = string.Empty;
}
