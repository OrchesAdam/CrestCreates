using CrestCreates.Domain.Shared.Entities;
using CrestCreates.Domain.Shared.Entities.Auditing;
using CrestCreates.Sample.AssetManagement.Domain;
using PalORM;

namespace CrestCreates.Issue197.P4aCrestRepositoryEvidence;

/// <summary>
/// 分配基线对照实体：与 <c>Asset</c> 逐列同构（17 列、同类型、同可空性），
/// 但走 PalORM 注解映射 + ObjectInitializer 物化（crest.3 既有形状），
/// 用于量化「外部映射 + StaticFactory 物化」相对既有路径的额外查询/分配成本。
/// </summary>
[Table("p4a_crest_baseline_assets")]
public class BaselineAssetRow : IAuditedEntity<Guid>, IMustHaveTenant, IMayHaveOrganization
{
    [Key(AutoIncrement = false)]
    [Column("id")]
    public Guid Id { get; set; }

    [Column("tenant_id")]
    public string TenantId { get; set; } = string.Empty;

    [Column("asset_tag")]
    public string AssetTag { get; set; } = string.Empty;

    [Column("name")]
    public string Name { get; set; } = string.Empty;

    [Column("description")]
    public string Description { get; set; } = string.Empty;

    [Column("category")]
    public string Category { get; set; } = string.Empty;

    [Column("organization_id")]
    public Guid? OrganizationId { get; set; }

    [Column("location")]
    public string? Location { get; set; }

    [Column("status")]
    public AssetStatus Status { get; set; }

    [Column("assigned_user_id")]
    public string? AssignedUserId { get; set; }

    [Column("active_assignment_id")]
    public Guid? ActiveAssignmentId { get; set; }

    [Column("maintenance_workflow_instance_id")]
    public string? MaintenanceWorkflowInstanceId { get; set; }

    [Column("concurrency_stamp")]
    public string ConcurrencyStamp { get; set; } = string.Empty;

    [Column("creation_time")]
    public DateTime CreationTime { get; set; }

    [Column("last_modification_time")]
    public DateTime? LastModificationTime { get; set; }

    [Column("creator_id")]
    public Guid? CreatorId { get; set; }

    [Column("last_modifier_id")]
    public Guid? LastModifierId { get; set; }
}
