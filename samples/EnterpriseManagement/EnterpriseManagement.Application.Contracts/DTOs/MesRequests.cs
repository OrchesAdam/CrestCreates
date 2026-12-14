namespace EnterpriseManagement.Application.Contracts.DTOs;

/// <summary>创建工单请求：生产订单由路由/载荷显式指定。</summary>
public sealed class CreateMesWorkOrderRequest
{
    public Guid ProductionOrderId { get; set; }
    public string OperationCode { get; set; } = string.Empty;
    public string OperationName { get; set; } = string.Empty;
    public int PlannedQuantity { get; set; }
}

/// <summary>工序报工请求：合格数不得超过报工数。</summary>
public sealed class ReportMesWorkRequest
{
    public int Quantity { get; set; }
    public int QualifiedQuantity { get; set; }
    public string? Note { get; set; }
}
