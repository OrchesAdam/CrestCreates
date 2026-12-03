using CrestCreates.Authorization.Abstractions;
using CrestCreates.Sample.AssetManagement.Contracts;

namespace CrestCreates.Sample.AssetManagement.Application.Authorization;

/// <summary>
/// The frozen asset permission catalog. Grant writes validate against this declaration and the
/// evaluation path reads the same catalog; the golden host seeds its role grants only after the
/// catalog exists.
/// </summary>
public sealed class AssetPermissionDefinitionProvider : IPermissionDefinitionProvider
{
    public void Define(IPermissionDefinitionContext context)
    {
        var group = context.AddGroup(AssetPermissions.GroupName, "Asset management");
        group.AddPermission(AssetPermissions.Assets.Read);
        group.AddPermission(AssetPermissions.Assets.Search);
        group.AddPermission(AssetPermissions.Assets.Register);
        group.AddPermission(AssetPermissions.Assets.Update);
        group.AddPermission(AssetPermissions.Assets.Assign);
        group.AddPermission(AssetPermissions.Assets.Return);
        group.AddPermission(AssetPermissions.Assets.Transfer);
        group.AddPermission(AssetPermissions.Assets.RequestMaintenance);
        group.AddPermission(AssetPermissions.Assets.CompleteMaintenance);
        group.AddPermission(AssetPermissions.Assets.ReleaseProduction);
    }
}
