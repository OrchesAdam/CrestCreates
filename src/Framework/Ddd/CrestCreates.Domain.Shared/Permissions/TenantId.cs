using System;
namespace CrestCreates.Domain.Shared.Permissions;

public readonly record struct TenantId
{
    public string? Value { get; }

    public bool IsEmpty => string.IsNullOrWhiteSpace(Value);

    public TenantId(string value)
        => Value = IdentityCanonicalizer.Canonicalize(value, "Tenant id");

    public static TenantId? From(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : new TenantId(value);

    public string RequireValue()
        => IsEmpty ? throw new InvalidOperationException("Tenant id is empty.") : Value!;

    public override string ToString() => Value ?? string.Empty;

    public static implicit operator string(TenantId id) => id.Value ?? string.Empty;
}
