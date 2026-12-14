namespace EnterpriseManagement.Application.Contracts.DTOs;

/// <summary>Approval-center projection of one pending HumanTask (requisition, OA document or agent tool approval).</summary>
public class ApprovalTaskDto
{
    public string HumanTaskId { get; set; } = string.Empty;

    /// <summary>requisition | leave | expense | agent</summary>
    public string TaskType { get; set; } = "requisition";

    public Guid RequisitionId { get; set; }
    public string Reason { get; set; } = string.Empty;
    public List<ApprovalLineDto> Lines { get; set; } = [];
    public string RequisitionNumber { get; set; } = string.Empty;

    /// <summary>OA/Agent 单据摘要；请购任务为空。</summary>
    public string DocumentTitle { get; set; } = string.Empty;

    /// <summary>Agent 审批对应的工具名；其他任务为空。</summary>
    public string ToolName { get; set; } = string.Empty;

    /// <summary>Agent 审批的工具参数（JSON 文本）；其他任务为空。</summary>
    public string ToolArguments { get; set; } = string.Empty;

    /// <summary>Agent 审批关联的会话 / 运行 / 轮次；其他任务为空。</summary>
    public string AgentSessionId { get; set; } = string.Empty;
    public string AgentRunId { get; set; } = string.Empty;
    public int AgentRound { get; set; }

    /// <summary>Agent 审批记录身份（框架 AgentChat approval id）；其他任务为空。</summary>
    public Guid AgentApprovalId { get; set; }

    public decimal Amount { get; set; }
    public string RequesterId { get; set; } = string.Empty;

    /// <summary>申请人显示名（解析失败时回退为身份前缀）。</summary>
    public string RequesterName { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; }
}

public class ApprovalLineDto
{
    public Guid MaterialId { get; set; }
    public string MaterialName { get; set; } = string.Empty;
    public decimal Quantity { get; set; }
    public decimal UnitPrice { get; set; }
}

public class ApprovalDecisionInput
{
    public string Comment { get; set; } = string.Empty;
}