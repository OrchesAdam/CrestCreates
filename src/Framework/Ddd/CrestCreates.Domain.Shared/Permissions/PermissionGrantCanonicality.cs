using System;

namespace CrestCreates.Domain.Shared.Permissions;

/// <summary>
/// A stored grant row is visible to evaluation and revocation only when every identity column is
/// already in canonical spelling. Historical rows in noncanonical case or GUID formats stay
/// invisible instead of being silently canonicalized into an identity a revoke cannot address.
/// </summary>
public static class PermissionGrantCanonicality
{
    public static bool IsCanonical(
        PermissionGrantProviderType providerType,
        string? providerKey,
        string? permissionName,
        PermissionGrantScope scope,
        string? tenantId)
        => HasCanonicalProviderKey(providerType, providerKey)
            && HasCanonicalPermissionName(permissionName)
            && HasCanonicalScopeAndTenant(scope, tenantId);

    public static bool HasCanonicalPermissionName(string? permissionName)
        => !string.IsNullOrWhiteSpace(permissionName)
            && string.Equals(permissionName, permissionName.Trim(), StringComparison.Ordinal);

    public static bool HasCanonicalScopeAndTenant(PermissionGrantScope scope, string? tenantId)
        => scope switch
        {
            PermissionGrantScope.Global => string.IsNullOrEmpty(tenantId),
            PermissionGrantScope.Tenant => IsCanonicalTenantId(tenantId),
            _ => false,
        };

    public static bool HasCanonicalProviderKey(PermissionGrantProviderType providerType, string? providerKey)
    {
        if (string.IsNullOrWhiteSpace(providerKey))
        {
            return false;
        }

        var canonical = providerType switch
        {
            PermissionGrantProviderType.User => new SubjectId(providerKey).Value,
            PermissionGrantProviderType.Role => RoleId.TryParse(providerKey, out var roleId)
                ? roleId.ToString()
                : null,
            PermissionGrantProviderType.AuthenticationProviderRole => TryCanonicalProviderRoleKey(providerKey),
            _ => null,
        };
        return canonical is not null && string.Equals(providerKey, canonical, StringComparison.Ordinal);
    }

    private static bool IsCanonicalTenantId(string? tenantId)
        => TenantId.From(tenantId) is { } canonical
            && string.Equals(tenantId, canonical.RequireValue(), StringComparison.Ordinal);

    private static string? TryCanonicalProviderRoleKey(string key)
    {
        var separatorIndex = key.IndexOf(':');
        if (separatorIndex <= 0 || separatorIndex == key.Length - 1)
        {
            return null;
        }

        var provider = key[..separatorIndex].Trim();
        var roleName = key[(separatorIndex + 1)..].Trim();
        return provider.Length == 0 || roleName.Length == 0 ? null : $"{provider}:{roleName}";
    }
}
