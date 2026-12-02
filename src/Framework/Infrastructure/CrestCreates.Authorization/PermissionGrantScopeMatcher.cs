using CrestCreates.Authorization.Abstractions;
using CrestCreates.Domain.Shared.Permissions;

namespace CrestCreates.Authorization;

internal static class PermissionGrantScopeMatcher
{
    public static bool Matches(PermissionGrantInfo grant, TenantId? tenantId)
    {
        if (grant.Scope == PermissionGrantScope.Global)
        {
            return true;
        }

        return tenantId is not null &&
               grant.TenantId is { } grantTenantId &&
               grantTenantId == tenantId.Value;
    }
}
