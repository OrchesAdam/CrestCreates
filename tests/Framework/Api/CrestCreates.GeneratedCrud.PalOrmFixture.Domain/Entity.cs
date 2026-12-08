using System;
using CrestCreates.Domain.Shared.Entities;
using PalORM;

namespace CrestCreates.GeneratedCrud.PalOrmFixture.Domain;

/// <summary>
/// Fixture identity base: the entity generator resolves the identity type from a base type named
/// <c>Entity&lt;TId&gt;</c>, and both PalORM generators walk the base chain for annotated members, so
/// the shared authored key column lives here exactly like a real DDD base entity.
/// </summary>
public abstract class Entity<TId> : IEntity<TId>, IEntityIdSetter<TId>
    where TId : IEquatable<TId>
{
    [Key(AutoIncrement = false)]
    [Column("id")]
    public TId Id { get; set; } = default!;

    void IEntityIdSetter<TId>.SetId(TId id) => Id = id;
}
