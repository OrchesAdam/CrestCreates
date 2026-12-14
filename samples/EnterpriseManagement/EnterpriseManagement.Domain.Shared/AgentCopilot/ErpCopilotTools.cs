namespace EnterpriseManagement.Domain.Shared.AgentCopilot;

/// <summary>
/// Business tool catalog of the ERP Copilot (P3.2/P3.3). The framework runtime only sees the
/// tool names granted per run; descriptions, risk and approval expectations live in the sample.
/// </summary>
public sealed record ErpCopilotTool(string Name, string Title, string Description, bool RequiresApproval);

public static class ErpCopilotTools
{
    public const string DashboardSummary = "erp.dashboard.summary";
    public const string StockBalances = "erp.stock.balances";
    public const string ProductionOrders = "erp.mes.production-orders";
    public const string CrmLeads = "erp.crm.leads";
    public const string RequisitionDraft = "erp.requisition.draft";
    public const string AnnouncementDraft = "oa.announcement.draft";

    public static readonly IReadOnlyList<ErpCopilotTool> All =
    [
        new(DashboardSummary, "经营看板", "汇总待审请购、低库存物料与本月购销金额。", RequiresApproval: false),
        new(StockBalances, "库存余额", "查询当前租户的库存余额明细。", RequiresApproval: false),
        new(ProductionOrders, "生产订单", "查询 MES 生产订单与执行状态。", RequiresApproval: false),
        new(CrmLeads, "CRM 线索", "查询 CRM 销售线索与阶段。", RequiresApproval: false),
        new(RequisitionDraft, "起草请购单", "为低库存物料创建请购草稿（高风险写操作，需人工审批）。", RequiresApproval: true),
        new(AnnouncementDraft, "起草公告", "把跨模块分析结论写成 OA 公告草稿（高风险写操作，需人工审批）。", RequiresApproval: true)
    ];

    public static string[] Names { get; } = All.Select(tool => tool.Name).ToArray();

    public static string[] HighRisk { get; } = All.Where(tool => tool.RequiresApproval)
        .Select(tool => tool.Name).ToArray();

    public static ErpCopilotTool? Find(string name)
        => All.FirstOrDefault(tool => string.Equals(tool.Name, name, StringComparison.Ordinal));
}
