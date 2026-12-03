using System;

namespace CrestCreates.Domain.Shared.Permissions;

/// <summary>
/// An ACL row is visible to evaluation, enumeration and revocation only when every identity
/// column is already in canonical spelling. Rows written outside the typed constructors stay
/// invisible instead of being silently canonicalized into a target that cannot be revoked.
/// Deny is only meaningful for user subjects; a non-user deny row is invisible as well.
/// </summary>
public static class ResourceAclCanonicality
{
    public static bool IsCanonical(
        string? tenantId,
        string? resourceType,
        string? resourceId,
        string? permissionName,
        PermissionGrantProviderType subjectKind,
        string? subjectKey,
        ResourceAclEffect effect)
        => PermissionGrantCanonicality.HasCanonicalScopeAndTenant(PermissionGrantScope.Tenant, tenantId)
            && HasCanonicalResourceKey(resourceType, resourceId)
            && PermissionGrantCanonicality.HasCanonicalPermissionName(permissionName)
            && PermissionGrantCanonicality.HasCanonicalProviderKey(subjectKind, subjectKey)
            && IsCanonicalEffect(subjectKind, effect);

    public static bool HasCanonicalResourceKey(string? resourceType, string? resourceId)
        => HasCanonicalResourceComponent(resourceType) && HasCanonicalResourceComponent(resourceId);

    public static bool IsCanonicalEffect(PermissionGrantProviderType subjectKind, ResourceAclEffect effect)
        => effect switch
        {
            ResourceAclEffect.Allow => true,
            ResourceAclEffect.Deny => subjectKind == PermissionGrantProviderType.User,
            _ => false,
        };

    private static bool HasCanonicalResourceComponent(string? value)
        => !string.IsNullOrWhiteSpace(value)
            && string.Equals(value, value.Trim(), StringComparison.Ordinal);
}
