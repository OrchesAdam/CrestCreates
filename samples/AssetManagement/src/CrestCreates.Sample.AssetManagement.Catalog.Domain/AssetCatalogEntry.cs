using CrestCreates.Domain.Shared.Attributes;
using CrestCreates.Domain.Shared.Entities;
using CrestCreates.Domain.Shared.Entities.Auditing;
using PalORM;

namespace CrestCreates.Sample.AssetManagement.Catalog.Domain;

/// <summary>
/// P5 D1 reference-data entity: an explicit CRUD-classified catalog entry with public setters and no
/// domain behaviors. The generated CRUD endpoints are its only write entry; the Asset aggregate track
/// stays separate and never exposes a generated write surface.
/// <para>PalOrm consumer shape (P4 D6/D7): the mapping annotations and the single writable
/// <c>[Key]</c> live on the authored base chain.</para>
/// </summary>
[Table("asset_catalog_entries")]
[Entity(OrmProvider = "PalOrm", GenerateAuditing = false, GeneratePermissions = false, CrudExposure = CrudExposure.Full)]
public class AssetCatalogEntry : Entity<Guid>, IMustHaveTenant, IAuditedEntity, IMayHaveOrganization
{
    [Column("tenant_id")]
    public string TenantId { get; set; } = string.Empty;

    [Column("code")]
    public string Code { get; set; } = string.Empty;

    [Column("name")]
    public string Name { get; set; } = string.Empty;

    [Column("description")]
    public string? Description { get; set; }

    [Column("sort_order")]
    public int SortOrder { get; set; }

    [Column("is_active")]
    public bool IsActive { get; set; }

    [Column("organization_id")]
    public Guid? OrganizationId { get; set; }

    [Column("concurrency_stamp")]
    public string ConcurrencyStamp { get; set; } = Guid.NewGuid().ToString();

    [Column("creator_id")]
    public Guid? CreatorId { get; set; }

    [Column("creation_time")]
    public DateTime CreationTime { get; set; }

    [Column("last_modification_time")]
    public DateTime? LastModificationTime { get; set; }

    [Column("last_modifier_id")]
    public Guid? LastModifierId { get; set; }
}
