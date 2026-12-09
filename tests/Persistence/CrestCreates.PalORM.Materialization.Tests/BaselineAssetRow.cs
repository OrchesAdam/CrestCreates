using CrestCreates.Domain.Entities;
using CrestCreates.Sample.AssetManagement.Domain;

namespace CrestCreates.PalORM.Materialization.Tests;

/// <summary>
/// R4-02 baseline: the same base chain and business shape as <c>Asset</c>, but every member keeps a
/// public setter, so the external mapping materializes it through the object-initializer strategy
/// (factory key omitted) instead of the stamped static factory. The only variable under observation
/// is the materialization strategy.
/// </summary>
public class BaselineAssetRow : MustHaveTenantOrganizationEntity<Guid>
{
    public BaselineAssetRow()
    {
    }

    // The base identity setter is protected; this forwarding shadow keeps a storage-free public
    // setter so the object-initializer path can assign the key column.
    public new Guid Id
    {
        get => base.Id;
        set => base.Id = value;
    }

    public string AssetTag { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public string? Location { get; set; }
    public AssetStatus Status { get; set; }
    public string? AssignedUserId { get; set; }
    public Guid? ActiveAssignmentId { get; set; }
    public string? MaintenanceWorkflowInstanceId { get; set; }
}
