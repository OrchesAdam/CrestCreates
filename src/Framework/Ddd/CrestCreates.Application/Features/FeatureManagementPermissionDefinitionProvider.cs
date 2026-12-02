using CrestCreates.Authorization.Abstractions;

namespace CrestCreates.Application.Features;

/// <summary>
/// Catalog definitions for the feature management platform permissions. Platform permissions that
/// only the host may administer are <see cref="PermissionAssignableScopes.HostOnly"/>; read and
/// tenant-scope administration remain assignable in tenant scope.
/// </summary>
public sealed class FeatureManagementPermissionDefinitionProvider : IPermissionDefinitionProvider
{
    public void Define(IPermissionDefinitionContext context)
    {
        var group = context.GetGroupOrNull("FeatureManagement")
                    ?? context.AddGroup("FeatureManagement", "Feature management");
        group.AddPermission(FeatureManagementPermissions.ReadValue, "Read feature definitions and values");
        group.AddPermission(
            FeatureManagementPermissions.ManageGlobalValue,
            "Manage feature values for the host (Global scope)",
            assignableScopes: PermissionAssignableScopes.HostOnly);
        group.AddPermission(FeatureManagementPermissions.ManageTenantValue, "Manage feature values for a tenant");
    }
}
