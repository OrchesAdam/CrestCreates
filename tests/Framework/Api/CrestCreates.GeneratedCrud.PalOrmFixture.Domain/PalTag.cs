using System;
using CrestCreates.Domain.Shared.Attributes;
using CrestCreates.Domain.Shared.Entities;
using PalORM;

namespace CrestCreates.GeneratedCrud.PalOrmFixture.Domain;

/// <summary>
/// #197 P4 S6 second feature aggregate: intentionally minimal (identity, name, creation time) so the
/// dual-feature activation acceptance proves two independently generated PalORM Features and their
/// shared JSON roots close together; persistence is exercised through <see cref="PalItem"/>.
/// </summary>
[Table("pal_generated_tag")]
[Entity(OrmProvider = "PalOrm", GenerateAuditing = false, GeneratePermissions = false, CrudExposure = CrudExposure.Full)]
public class PalTag : Entity<Guid>
{
    [Column("name")]
    public string Name { get; set; } = string.Empty;

    [Column("creation_time")]
    public DateTime CreationTime { get; set; }
}
