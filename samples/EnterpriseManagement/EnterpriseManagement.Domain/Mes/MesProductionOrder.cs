using CrestCreates.Domain.Entities;
using CrestCreates.Domain.Shared.Attributes;
using EnterpriseManagement.Domain.Shared.Enums;

namespace EnterpriseManagement.Domain.Entities;

/// <summary>
/// P1.6 MES 模块脚手架聚合：PalORM 持久化路线的首个实体。
/// 持久化映射由 EnterpriseManagement.Persistence.PalORM 的外部映射声明承担
/// （crest.4 crest.palorm 映射 + 版本化 SQL），本层保持 ORM-free。
/// </summary>
[Entity]
public sealed class MesProductionOrder : MustHaveTenantOrganizationEntity<Guid>
{
    public string OrderNumber { get; private set; } = string.Empty;
    public string MaterialCode { get; private set; } = string.Empty;
    public int Quantity { get; private set; }
    public MesProductionOrderStatus Status { get; private set; } = MesProductionOrderStatus.Draft;
    public DateTime PlannedStartDate { get; private set; }

    private MesProductionOrder() { }

    public MesProductionOrder(
        Guid id,
        string tenantId,
        string orderNumber,
        string materialCode,
        int quantity,
        DateTime plannedStartDate,
        Guid? organizationId,
        string? creatorId)
    {
        Id = id;
        TenantId = Require(tenantId, nameof(tenantId), 100);
        OrderNumber = ValidateOrderNumber(orderNumber);
        SetPlan(materialCode, quantity, plannedStartDate);
        OrganizationId = organizationId;
        CreatorId = Guid.TryParse(creatorId, out var parsed) ? parsed : null;
        CreationTime = DateTime.UtcNow;
        Status = MesProductionOrderStatus.Draft;
    }

    [EntityMaterializer]
    public static MesProductionOrder Rehydrate(
        Guid id,
        string tenantId,
        string orderNumber,
        string materialCode,
        int quantity,
        MesProductionOrderStatus status,
        DateTime plannedStartDate,
        Guid? organizationId,
        string concurrencyStamp,
        DateTime creationTime,
        DateTime? lastModificationTime,
        Guid? creatorId,
        Guid? lastModifierId)
    {
        return new MesProductionOrder
        {
            Id = id,
            TenantId = tenantId,
            OrderNumber = orderNumber,
            MaterialCode = materialCode,
            Quantity = quantity,
            Status = status,
            PlannedStartDate = plannedStartDate,
            OrganizationId = organizationId,
            ConcurrencyStamp = concurrencyStamp,
            CreationTime = creationTime,
            LastModificationTime = lastModificationTime,
            CreatorId = creatorId,
            LastModifierId = lastModifierId
        };
    }

    public void UpdatePlan(string materialCode, int quantity, DateTime plannedStartDate, string? modifierId)
    {
        if (Status != MesProductionOrderStatus.Draft)
            throw Invalid($"Production order '{OrderNumber}' is no longer editable in status '{Status}'.");
        SetPlan(materialCode, quantity, plannedStartDate);
        Touch(modifierId);
    }

    public void Release(string? modifierId)
    {
        if (Status != MesProductionOrderStatus.Draft)
            throw Invalid($"Production order '{OrderNumber}' cannot be released from status '{Status}'.");
        Status = MesProductionOrderStatus.Released;
        Touch(modifierId);
    }

    public void Start(string? modifierId)
    {
        if (Status != MesProductionOrderStatus.Released)
            throw Invalid($"Production order '{OrderNumber}' cannot start from status '{Status}'.");
        Status = MesProductionOrderStatus.InProduction;
        Touch(modifierId);
    }

    public void Complete(string? modifierId)
    {
        if (Status != MesProductionOrderStatus.InProduction)
            throw Invalid($"Production order '{OrderNumber}' cannot complete from status '{Status}'.");
        Status = MesProductionOrderStatus.Completed;
        Touch(modifierId);
    }

    private void SetPlan(string materialCode, int quantity, DateTime plannedStartDate)
    {
        MaterialCode = Require(materialCode, nameof(materialCode), 64);
        if (quantity <= 0)
            throw new ArgumentException("Quantity must be positive.", nameof(quantity));
        Quantity = quantity;
        PlannedStartDate = plannedStartDate.Kind == DateTimeKind.Utc
            ? plannedStartDate
            : plannedStartDate.ToUniversalTime();
    }

    private void Touch(string? modifierId)
    {
        LastModificationTime = DateTime.UtcNow;
        LastModifierId = Guid.TryParse(modifierId, out var parsed) ? parsed : null;
        // ConcurrencyStamp 归持久化独占轮换（与 Asset 聚合同约定）：条件写以旧戳为 guard。
    }

    private static string ValidateOrderNumber(string value)
    {
        var number = Require(value, nameof(value), 64);
        if (number.Any(char.IsWhiteSpace))
            throw new ArgumentException("OrderNumber cannot contain whitespace.", nameof(value));
        return number;
    }

    private static string Require(string value, string name, int max)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Trim().Length > max)
            throw new ArgumentException($"{name} is required and must be at most {max} characters.", name);
        return value.Trim();
    }

    private static InvalidOperationException Invalid(string message) => new(message);
}
