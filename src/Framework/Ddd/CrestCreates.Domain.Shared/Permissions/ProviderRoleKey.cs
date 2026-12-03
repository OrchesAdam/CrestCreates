using System;
namespace CrestCreates.Domain.Shared.Permissions;

public readonly record struct ProviderRoleKey
{
    public string Provider { get; }

    public string RoleName { get; }

    public bool IsEmpty
        => string.IsNullOrWhiteSpace(Provider) || string.IsNullOrWhiteSpace(RoleName);

    public ProviderRoleKey(string provider, string roleName)
    {
        Provider = ValidateProvider(provider);
        RoleName = ValidateRoleName(roleName);
    }

    public static ProviderRoleKey Parse(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException("Provider role key cannot be empty.", nameof(value));
        }

        var separatorIndex = value.IndexOf(':');
        if (separatorIndex <= 0 || separatorIndex == value.Length - 1)
        {
            throw new ArgumentException(
                $"Provider role key '{value}' must use the '{{provider}}:{{role}}' form.", nameof(value));
        }

        return new ProviderRoleKey(value[..separatorIndex], value[(separatorIndex + 1)..]);
    }

    private static string ValidateProvider(string provider)
    {
        if (string.IsNullOrWhiteSpace(provider))
        {
            throw new ArgumentException("Authentication provider cannot be empty.", nameof(provider));
        }

        var trimmed = provider.Trim();
        return trimmed.Contains(':')
            ? throw new ArgumentException("Authentication provider cannot contain ':'.", nameof(provider))
            : trimmed;
    }

    private static string ValidateRoleName(string roleName)
        => string.IsNullOrWhiteSpace(roleName)
            ? throw new ArgumentException("Provider role name cannot be empty.", nameof(roleName))
            : roleName.Trim();

    public override string ToString() => $"{Provider}:{RoleName}";

    public static implicit operator string(ProviderRoleKey key) => key.ToString();
}
