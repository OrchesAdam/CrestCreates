using CrestCreates.Authorization.Abstractions;

namespace CrestCreates.Application.Organization;

public sealed class OrganizationManagementPermissionDefinitionProvider : IPermissionDefinitionProvider
{
    public void Define(IPermissionDefinitionContext context)
    {
        var group = context.GetGroupOrNull("OrganizationManagement")
                    ?? context.AddGroup("OrganizationManagement", "Organization management");
        group.AddPermission(OrganizationManagementPermissions.Read, "Read organization units, positions and memberships");
        group.AddPermission(OrganizationManagementPermissions.Manage, "Create, update, deactivate and assign organization structure");
    }
}
