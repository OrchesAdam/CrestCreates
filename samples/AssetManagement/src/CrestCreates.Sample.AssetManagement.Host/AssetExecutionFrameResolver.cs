using CrestCreates.Authorization.Abstractions;
using CrestCreates.Core.Abstractions.Identity;
using CrestCreates.Domain.Shared.Permissions;
using CrestCreates.MultiTenancy.Abstract;
using Microsoft.Extensions.DependencyInjection;

namespace CrestCreates.Sample.AssetManagement.Host;

/// <summary>
/// The golden host has no identity directory: the header-asserted execution identity is its only
/// identity truth, so it supplies the admission resolver instead of the kernel's directory-backed
/// one. The frame never carries a superadmin fact — the sample has no directory record that could
/// establish one.
/// </summary>
public sealed class AssetExecutionFrameResolver(
    ICurrentUser currentUser,
    ITenantContext tenantContext,
    IPermissionRoleResolver permissionRoleResolver,
    IPermissionGrantManager permissionGrantManager) : IExecutionFrameResolver
{
    public async Task<ExecutionFrameResolution> ResolveAsync(
        ExecutionFrameResolutionContext context,
        CancellationToken cancellationToken = default)
    {
        var tenantId = TenantId.From(tenantContext.CurrentTenantId);
        var subjectId = currentUser.IsAuthenticated ? SubjectId.From(currentUser.Id) : null;
        if (subjectId is null)
        {
            return ExecutionFrameResolution.Success(ExecutionFrame.CreateAnonymous(tenantId));
        }

        var roleNames = currentUser.Roles
            .Select(roleName => roleName.Trim())
            .Where(roleName => roleName.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        var roleIds = new List<RoleId>();
        foreach (var roleName in roleNames)
        {
            if (await permissionRoleResolver.ResolveRoleIdAsync(roleName, cancellationToken) is { } roleId)
            {
                roleIds.Add(roleId);
            }
        }

        var distinctRoleIds = roleIds.Distinct().ToArray();
        var permissions = await permissionGrantManager.GetEffectivePermissionsAsync(
            subjectId.Value, distinctRoleIds, tenantId, cancellationToken);

        return ExecutionFrameResolution.Success(new ExecutionFrame(
            isAuthenticated: true,
            isSuperAdmin: false,
            subjectId: subjectId,
            tenantId: tenantId,
            subjectTenantId: tenantId,
            authenticationProvider: null,
            roleNames: roleNames,
            roleIds: distinctRoleIds,
            providerRoleKeys: null,
            permissions: permissions));
    }
}

public static class AssetExecutionFrameResolverRegistration
{
    /// <summary>
    /// Registers the host resolver before <c>AddCrestAuthorization</c> so its TryAdd default
    /// (directory-repository backed) never lands a descriptor this host cannot satisfy.
    /// </summary>
    public static IServiceCollection AddAssetExecutionFrameResolver(this IServiceCollection services)
        => services.AddScoped<IExecutionFrameResolver, AssetExecutionFrameResolver>();
}
