using CrestCreates.Domain.Shared.Entities;
using PalORM;

namespace CrestCreates.Sample.AssetManagement.Catalog.Domain;

/// <summary>
/// P5 S2 consumer identity base for the PalORM CRUD track (same authored shape as the P4 PalOrm
/// fixture): the entity generator resolves the identity type from a base type named
/// <c>Entity&lt;TId&gt;</c>, and both PalORM generators walk the base chain for annotated members, so
/// the shared key column is declared exactly once here.
/// </summary>
public abstract class Entity<TId> : IEntity<TId>, IEntityIdSetter<TId>
    where TId : IEquatable<TId>
{
    [Key(AutoIncrement = false)]
    [Column("id")]
    public TId Id { get; set; } = default!;

    void IEntityIdSetter<TId>.SetId(TId id) => Id = id;
}
