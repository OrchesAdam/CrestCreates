using System;
namespace CrestCreates.Domain.Shared.Permissions;

public readonly record struct ResourceId
{
    public string? Value { get; }

    public bool IsEmpty => string.IsNullOrWhiteSpace(Value);

    private ResourceId(string value) => Value = value;

    /// <summary>
    /// The only way to create a resource id: its owning resource-type canonicalizer supplies the
    /// finished key. Raw request text must be canonicalized by that owner first; values with
    /// surrounding whitespace are rejected instead of being silently trimmed here.
    /// </summary>
    public static ResourceId FromCanonical(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException("Resource id cannot be empty.", nameof(value));
        }

        return string.Equals(value, value.Trim(), StringComparison.Ordinal)
            ? new ResourceId(value)
            : throw new ArgumentException("Resource id must already be canonical.", nameof(value));
    }

    public string RequireValue()
        => IsEmpty ? throw new InvalidOperationException("Resource id is empty.") : Value!;

    public override string ToString() => Value ?? string.Empty;

    public static implicit operator string(ResourceId id) => id.Value ?? string.Empty;
}
