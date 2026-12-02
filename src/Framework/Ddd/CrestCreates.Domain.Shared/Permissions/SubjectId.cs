using System;
namespace CrestCreates.Domain.Shared.Permissions;

public readonly record struct SubjectId
{
    public string? Value { get; }

    public bool IsEmpty => string.IsNullOrWhiteSpace(Value);

    public SubjectId(string value)
        => Value = IdentityCanonicalizer.Canonicalize(value, "Subject id");

    public static SubjectId? From(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : new SubjectId(value);

    public string RequireValue()
        => IsEmpty ? throw new InvalidOperationException("Subject id is empty.") : Value!;

    public override string ToString() => Value ?? string.Empty;

    public static implicit operator string(SubjectId id) => id.Value ?? string.Empty;
}
