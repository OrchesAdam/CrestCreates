namespace EnterpriseManagement.Domain.Shared.Constants;

public static class ErpContractIds
{
    // 与框架 CrestCreates.Platform.Agent.Contracts.AgentChatPermissions 的值一致；示例数据层
    // 不引用平台运行时程序集，种子以稳定字符串授权审批中心使用者的 Agent 审批权限。
    public const string AgentChatApprovalSearchPermission = "AgentChat.ApprovalSearch";
    public const string AgentChatApprovalDecidePermission = "AgentChat.ApprovalDecide";

    public const string RequisitionApprovalHumanTask = "ht_erp_requisition_approval";
    public const string RequisitionApprovalWorkflow = "wf_erp_requisition_approval";
    public const string RequisitionApprovalForm = "form_erp_requisition_approval";
    public const string RequisitionDecisionSchema = "schema_erp_requisition_decision";

    public const string RequisitionDecisionConsumerId = "crest.erp.requisition-decision/v1";
    public const string RequisitionDecisionTypeId = "crest.erp.requisition-decision/v1";

    public const string StockPostedContractId = "crest.erp.stock-posted/v1";
    public const string StockPostedConsumerId = "crest.erp.stock-posted-inbox/v1";

    public const string SalesApprovalHumanTask = "ht_erp_sales_approval";
    public const string SalesApprovalWorkflow = "wf_erp_sales_approval";
    public const string SalesApprovalForm = "form_erp_sales_approval";
    public const string SalesDecisionSchema = "schema_erp_sales_decision";
    public const string SalesDecisionConsumerId = "crest.erp.sales-decision/v1";
    public const string SalesDecisionTypeId = "crest.erp.sales-decision/v1";
    public const string SalesManagerRole = "sales-manager";

    public const string ProcurementManagerRole = "procurement-manager";

    // P2.3：OA 通用审批（请假/报销共用单条 HumanTask 工作流，输入袋携带单据类型与身份）。
    // P3.3 Agent 工具审批：高风险写工具的 HumanTask 审批链（示例侧承载，决策经工具体系恢复运行）。
    public const string AgentApprovalHumanTask = "ht_erp_agent_approval";
    public const string AgentApprovalWorkflow = "wf_erp_agent_approval";
    public const string AgentApprovalForm = "form_erp_agent_approval";
    public const string AgentApprovalSchema = "schema_erp_agent_approval";
    public const string AgentDecisionConsumerId = "crest.erp.agent-decision/v1";
    public const string AgentDecisionTypeId = "crest.erp.agent-decision/v1";
    public const string AgentApprovalTaskType = "agent";

    public const string OaApprovalHumanTask = "ht_oa_approval";
    public const string OaApprovalWorkflow = "wf_oa_approval";
    public const string OaApprovalForm = "form_oa_approval";
    public const string OaApprovalSchema = "schema_oa_approval";
    public const string OaDecisionConsumerId = "crest.erp.oa-decision/v1";
    public const string OaDecisionTypeId = "crest.erp.oa-decision/v1";
    public const string OaApproverRole = "oa-approver";

    public const string OaDocumentTypeLeave = "leave";
    public const string OaDocumentTypeExpense = "expense";

    // P3.4 Agent 问责证据的动作名（审计信封 action kind / name；语义字符串守卫要求调用方引用常量）。
    public const string AgentToolAuditAction = "agent.tool";
    public const string AgentApprovalAuditAction = "agent.approval";
    public const string AgentApprovalRequiredAction = "approval-required";
    public const string AgentApprovalDecidedAction = "approval-decided";
}