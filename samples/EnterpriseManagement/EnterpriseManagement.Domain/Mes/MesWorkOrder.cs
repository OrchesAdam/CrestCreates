using CrestCreates.Domain.Entities;
using CrestCreates.Domain.Shared.Attributes;
using EnterpriseManagement.Domain.Shared.Enums;

namespace EnterpriseManagement.Domain.Entities;

/// <summary>
/// MES 工单（生产订单下的工序执行单元）。PalORM 外部映射在
/// EnterpriseManagement.Persistence.PalORM；报工流水是独立插入型聚合。
/// </summary>
[Entity]
public sealed class MesWorkOrder : MustHaveTenantOrganizationEntity<Guid>
{
    public Guid ProductionOrderId { get; private set; }
    public string OperationCode { get; private set; } = string.Empty;
    public string OperationName { get; private set; } = string.Empty;
    public int PlannedQuantity { get; private set; }
    public int CompletedQuantity { get; private set; }
    public int QualifiedQuantity { get; private set; }
    public MesWorkOrderStatus Status { get; private set; } = MesWorkOrderStatus.Planned;
    public DateTime? StartedAt { get; private set; }
    public DateTime? CompletedAt { get; private set; }

    private MesWorkOrder() { }

    public MesWorkOrder(
        Guid id,
        string tenantId,
        Guid productionOrderId,
        string operationCode,
        string operationName,
        int plannedQuantity,
        Guid? organizationId,
        string? creatorId)
    {
        Id = id;
        TenantId = Require(tenantId, nameof(tenantId), 100);
        if (productionOrderId == Guid.Empty)
            throw new ArgumentException("ProductionOrderId is required.", nameof(productionOrderId));
        ProductionOrderId = productionOrderId;
        OperationCode = ValidateOperationCode(operationCode);
        OperationName = Require(operationName, nameof(operationName), 100);
        if (plannedQuantity <= 0)
            throw new ArgumentException("PlannedQuantity must be positive.", nameof(plannedQuantity));
        PlannedQuantity = plannedQuantity;
        OrganizationId = organizationId;
        CreatorId = Guid.TryParse(creatorId, out var parsed) ? parsed : null;
        CreationTime = DateTime.UtcNow;
        Status = MesWorkOrderStatus.Planned;
    }

    [EntityMaterializer]
    public static MesWorkOrder Rehydrate(
        Guid id,
        string tenantId,
        Guid productionOrderId,
        string operationCode,
        string operationName,
        int plannedQuantity,
        int completedQuantity,
        int qualifiedQuantity,
        MesWorkOrderStatus status,
        DateTime? startedAt,
        DateTime? completedAt,
        Guid? organizationId,
        string concurrencyStamp,
        DateTime creationTime,
        DateTime? lastModificationTime,
        Guid? creatorId,
        Guid? lastModifierId)
    {
        return new MesWorkOrder
        {
            Id = id,
            TenantId = tenantId,
            ProductionOrderId = productionOrderId,
            OperationCode = operationCode,
            OperationName = operationName,
            PlannedQuantity = plannedQuantity,
            CompletedQuantity = completedQuantity,
            QualifiedQuantity = qualifiedQuantity,
            Status = status,
            StartedAt = startedAt,
            CompletedAt = completedAt,
            OrganizationId = organizationId,
            ConcurrencyStamp = concurrencyStamp,
            CreationTime = creationTime,
            LastModificationTime = lastModificationTime,
            CreatorId = creatorId,
            LastModifierId = lastModifierId
        };
    }

    public void Start(string? modifierId)
    {
        if (Status != MesWorkOrderStatus.Planned)
            throw Invalid($"Work order '{OperationCode}' cannot start from status '{Status}'.");
        Status = MesWorkOrderStatus.InProgress;
        StartedAt = DateTime.UtcNow;
        Touch(modifierId);
    }

    public void Report(int quantity, int qualifiedQuantity, string? modifierId)
    {
        if (Status != MesWorkOrderStatus.InProgress)
            throw Invalid($"Work order '{OperationCode}' cannot accept reports in status '{Status}'.");
        if (quantity <= 0)
            throw new ArgumentException("Quantity must be positive.", nameof(quantity));
        if (qualifiedQuantity < 0 || qualifiedQuantity > quantity)
            throw new ArgumentException("QualifiedQuantity must be between 0 and Quantity.", nameof(qualifiedQuantity));
        CompletedQuantity += quantity;
        QualifiedQuantity += qualifiedQuantity;
        Touch(modifierId);
    }

    public void Complete(string? modifierId)
    {
        if (Status != MesWorkOrderStatus.InProgress)
            throw Invalid($"Work order '{OperationCode}' cannot complete from status '{Status}'.");
        if (CompletedQuantity < PlannedQuantity)
            throw Invalid(
                $"Work order '{OperationCode}' reported {CompletedQuantity} of {PlannedQuantity}; complete is not allowed.");
        Status = MesWorkOrderStatus.Completed;
        CompletedAt = DateTime.UtcNow;
        Touch(modifierId);
    }

    private void Touch(string? modifierId)
    {
        LastModificationTime = DateTime.UtcNow;
        LastModifierId = Guid.TryParse(modifierId, out var parsed) ? parsed : null;
    }

    private static string ValidateOperationCode(string value)
    {
        var code = Require(value, nameof(value), 32);
        if (code.Any(char.IsWhiteSpace))
            throw new ArgumentException("OperationCode cannot contain whitespace.", nameof(value));
        return code;
    }

    private static string Require(string value, string name, int max)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Trim().Length > max)
            throw new ArgumentException($"{name} is required and must be at most {max} characters.", name);
        return value.Trim();
    }

    private static InvalidOperationException Invalid(string message) => new(message);
}

/// <summary>报工流水：插入即事实，不提供修改/删除领域行为。</summary>
[Entity]
public sealed class MesOperationReport : MustHaveTenantOrganizationEntity<Guid>
{
    public Guid WorkOrderId { get; private set; }
    public Guid ProductionOrderId { get; private set; }
    public int Quantity { get; private set; }
    public int QualifiedQuantity { get; private set; }
    public string? Note { get; private set; }
    public Guid ReportedByUserId { get; private set; }
    public DateTime ReportedAt { get; private set; }

    private MesOperationReport() { }

    public MesOperationReport(
        Guid id,
        string tenantId,
        Guid workOrderId,
        Guid productionOrderId,
        int quantity,
        int qualifiedQuantity,
        string? note,
        Guid reportedByUserId,
        Guid? organizationId,
        string? creatorId)
    {
        Id = id;
        TenantId = Require(tenantId, nameof(tenantId), 100);
        if (workOrderId == Guid.Empty)
            throw new ArgumentException("WorkOrderId is required.", nameof(workOrderId));
        if (productionOrderId == Guid.Empty)
            throw new ArgumentException("ProductionOrderId is required.", nameof(productionOrderId));
        if (quantity <= 0)
            throw new ArgumentException("Quantity must be positive.", nameof(quantity));
        if (qualifiedQuantity < 0 || qualifiedQuantity > quantity)
            throw new ArgumentException("QualifiedQuantity must be between 0 and Quantity.", nameof(qualifiedQuantity));
        WorkOrderId = workOrderId;
        ProductionOrderId = productionOrderId;
        Quantity = quantity;
        QualifiedQuantity = qualifiedQuantity;
        Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        ReportedByUserId = reportedByUserId;
        ReportedAt = DateTime.UtcNow;
        OrganizationId = organizationId;
        CreatorId = Guid.TryParse(creatorId, out var parsed) ? parsed : null;
        CreationTime = DateTime.UtcNow;
    }

    [EntityMaterializer]
    public static MesOperationReport Rehydrate(
        Guid id,
        string tenantId,
        Guid workOrderId,
        Guid productionOrderId,
        int quantity,
        int qualifiedQuantity,
        string? note,
        Guid reportedByUserId,
        DateTime reportedAt,
        Guid? organizationId,
        string concurrencyStamp,
        DateTime creationTime,
        DateTime? lastModificationTime,
        Guid? creatorId,
        Guid? lastModifierId)
    {
        return new MesOperationReport
        {
            Id = id,
            TenantId = tenantId,
            WorkOrderId = workOrderId,
            ProductionOrderId = productionOrderId,
            Quantity = quantity,
            QualifiedQuantity = qualifiedQuantity,
            Note = note,
            ReportedByUserId = reportedByUserId,
            ReportedAt = reportedAt,
            OrganizationId = organizationId,
            ConcurrencyStamp = concurrencyStamp,
            CreationTime = creationTime,
            LastModificationTime = lastModificationTime,
            CreatorId = creatorId,
            LastModifierId = lastModifierId
        };
    }

    private static string Require(string value, string name, int max)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Trim().Length > max)
            throw new ArgumentException($"{name} is required and must be at most {max} characters.", name);
        return value.Trim();
    }
}
