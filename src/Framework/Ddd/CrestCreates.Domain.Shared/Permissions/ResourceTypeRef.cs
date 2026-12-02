using System;
namespace CrestCreates.Domain.Shared.Permissions;

public readonly record struct ResourceTypeRef
{
    public string? Value { get; }

    public bool IsEmpty => string.IsNullOrWhiteSpace(Value);

    public ResourceTypeRef(string value)
        => Value = string.IsNullOrWhiteSpace(value)
            ? throw new ArgumentException("Resource type cannot be empty.", nameof(value))
            : value.Trim();

    public string RequireValue()
        => IsEmpty ? throw new InvalidOperationException("Resource type is empty.") : Value!;

    public override string ToString() => Value ?? string.Empty;

    public static implicit operator string(ResourceTypeRef type) => type.Value ?? string.Empty;
}
