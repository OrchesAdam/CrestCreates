using System;
namespace CrestCreates.Domain.Shared.Permissions;

public readonly record struct RoleId
{
    public Guid Value { get; }

    public bool IsEmpty => Value == Guid.Empty;

    public RoleId(Guid value)
        => Value = value == Guid.Empty
            ? throw new ArgumentException("Role id cannot be empty.", nameof(value))
            : value;

    public static RoleId Parse(string value)
        => Guid.TryParse(value, out var id) && id != Guid.Empty
            ? new RoleId(id)
            : throw new ArgumentException($"Role id '{value}' is not a valid role id.", nameof(value));

    public static bool TryParse(string? value, out RoleId roleId)
    {
        if (Guid.TryParse(value, out var id) && id != Guid.Empty)
        {
            roleId = new RoleId(id);
            return true;
        }

        roleId = default;
        return false;
    }

    public override string ToString() => Value.ToString("D");

    public static implicit operator string(RoleId id) => id.ToString();
}
