using System;
using CrestCreates.Domain.Shared.Attributes;
using CrestCreates.Domain.Shared.Entities;
using CrestCreates.Domain.Shared.Entities.Auditing;
using PalORM;

namespace CrestCreates.GeneratedCrud.PalOrmFixture.Domain;

/// <summary>
/// #197 P4 S6 fixture aggregate root: the full Crest write shape (tenant + soft delete + string
/// concurrency stamp + creator ownership + organization ownership + audit) mapped through the
/// authored PalORM annotation set. The DTOs, the service surface, the typed query adapter and the
/// JSON roots are materialized by the CRUD toolchain in the Feature assembly; this assembly owns
/// only the entity and the generator-emitted PalORM repository/mapping description.
/// </summary>
[Table("pal_generated_item")]
[Entity(OrmProvider = "PalOrm", GenerateAuditing = false, GeneratePermissions = false, CrudExposure = CrudExposure.Full)]
public class PalItem : Entity<Guid>, IMustHaveTenant, ISoftDelete, IAuditedEntity, IMayHaveOrganization
{
    [Column("tenant_id")]
    public string TenantId { get; set; } = string.Empty;

    [Column("name")]
    public string Name { get; set; } = string.Empty;

    [Column("description")]
    public string? Description { get; set; }

    [Column("price")]
    public decimal Price { get; set; }

    [Column("stock")]
    public int Stock { get; set; }

    [Column("is_active")]
    public bool IsActive { get; set; }

    [Column("owner_id")]
    public Guid? OwnerId { get; set; }

    [Column("status")]
    public PalItemStatus Status { get; set; }

    [Column("is_deleted")]
    public bool IsDeleted { get; set; }

    [Column("deletion_time")]
    public DateTime? DeletionTime { get; set; }

    [Column("deleter_id")]
    public Guid? DeleterId { get; set; }

    [Column("concurrency_stamp")]
    public string ConcurrencyStamp { get; set; } = string.Empty;

    [Column("creator_id")]
    public Guid? CreatorId { get; set; }

    [Column("organization_id")]
    public Guid? OrganizationId { get; set; }

    [Column("creation_time")]
    public DateTime CreationTime { get; set; }

    [Column("last_modification_time")]
    public DateTime? LastModificationTime { get; set; }

    [Column("last_modifier_id")]
    public Guid? LastModifierId { get; set; }
}

public enum PalItemStatus
{
    Draft = 0,
    Active = 1,
    Retired = 2
}
