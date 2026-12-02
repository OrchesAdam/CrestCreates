using CrestCreates.Authorization.Abstractions;
using CrestCreates.Domain.Repositories.Permission;
using CrestCreates.Domain.Shared.Permissions;
using CrestCreates.MultiTenancy.Abstract;
using Microsoft.Extensions.Logging;

namespace CrestCreates.Authorization;

/// <summary>
/// Resolves role names against the tenant catalog and returns the role identity used by grants.
/// Role names only enter authorization here; grant keys are always <see cref="RoleId"/>.
/// </summary>
public sealed class RoleRepositoryPermissionRoleResolver : IPermissionRoleResolver
{
    private readonly IRoleRepository _roleRepository;
    private readonly ICurrentTenant _currentTenant;
    private readonly ILogger<RoleRepositoryPermissionRoleResolver> _logger;

    public RoleRepositoryPermissionRoleResolver(
        IRoleRepository roleRepository,
        ICurrentTenant currentTenant,
        ILogger<RoleRepositoryPermissionRoleResolver> logger)
    {
        _roleRepository = roleRepository;
        _currentTenant = currentTenant;
        _logger = logger;
    }

    public async Task<RoleId?> ResolveRoleIdAsync(string roleName, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(roleName))
        {
            return null;
        }

        var tenantId = TenantId.From(_currentTenant.Id);
        if (tenantId is null)
        {
            // Host contexts have no catalog tenant to resolve role names against. Host role
            // grants enter through the execution frame instead of a name-based fallback.
            return null;
        }

        var normalizedName = roleName.Trim();
        var role = await _roleRepository.FindByNameAsync(
            normalizedName, tenantId.Value.RequireValue(), cancellationToken);

        // Database collations can match extra rows. Ordinal comparison decides which role the
        // name denotes, and the row must belong to the bound tenant resolved above.
        if (role is null ||
            !role.IsActive ||
            !string.Equals(role.Name, normalizedName, StringComparison.Ordinal) ||
            TenantId.From(role.TenantId) != tenantId)
        {
            _logger.LogDebug("Role '{RoleName}' not found as an active role in the current tenant", roleName);
            return null;
        }

        return new RoleId(role.Id);
    }
}
