using System;
namespace CrestCreates.Domain.Shared.Permissions;

/// <summary>
/// The instance identity of an authorization target: the declared resource type plus the
/// canonical id its owning type produced. Raw request text never becomes a resource id directly;
/// the resource type canonicalizes first and matching stays ordinal.
/// </summary>
public readonly record struct ResourceRef
{
    public ResourceTypeRef Type { get; }

    public ResourceId Id { get; }

    public ResourceRef(ResourceTypeRef type, ResourceId id)
    {
        if (type.IsEmpty)
        {
            throw new ArgumentException("Resource type cannot be empty.", nameof(type));
        }

        if (id.IsEmpty)
        {
            throw new ArgumentException("Resource id cannot be empty.", nameof(id));
        }

        Type = type;
        Id = id;
    }

    public bool IsEmpty => Type.IsEmpty || Id.IsEmpty;

    public override string ToString() => IsEmpty ? string.Empty : $"{Type.Value}:{Id.Value}";
}
