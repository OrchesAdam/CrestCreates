using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.Core.Abstractions.Identity;
using CrestCreates.Domain.Shared.Permissions;
using CrestCreates.MultiTenancy.Abstract;
using Microsoft.Extensions.Logging;

namespace CrestCreates.Authorization;

public class PermissionChecker : IPermissionChecker
{
    public const string AuthenticationProviderClaimType = AuthenticationProviderClaimTypes.AuthenticationProvider;

    private readonly IPermissionGrantManager _permissionGrantManager;
    private readonly IPermissionRoleResolver _permissionRoleResolver;
    private readonly ICurrentPrincipalAccessor _principalAccessor;
    private readonly ICurrentUser _currentUser;
    private readonly ICurrentTenant _currentTenant;
    private readonly ILogger<PermissionChecker> _logger;

    public PermissionChecker(
        IPermissionGrantManager permissionGrantManager,
        IPermissionRoleResolver permissionRoleResolver,
        ICurrentPrincipalAccessor principalAccessor,
        ICurrentUser currentUser,
        ICurrentTenant currentTenant,
        ILogger<PermissionChecker> logger)
    {
        _permissionGrantManager = permissionGrantManager;
        _permissionRoleResolver = permissionRoleResolver;
        _principalAccessor = principalAccessor;
        _currentUser = currentUser;
        _currentTenant = currentTenant;
        _logger = logger;
    }

    public Task<bool> IsGrantedAsync(PermissionName permissionName)
    {
        return IsGrantedAsync(_principalAccessor.Principal, permissionName);
    }

    public async Task<bool> IsGrantedAsync(ClaimsPrincipal principal, PermissionName permissionName)
    {
        if (principal?.Identity == null || !principal.Identity.IsAuthenticated)
        {
            return false;
        }

        if (IsSuperAdmin(principal))
        {
            _logger.LogDebug("Permission '{Permission}' granted to super admin", permissionName);
            return true;
        }

        var permissions = await GetEffectivePermissionsAsync(principal);
        var result = permissions.Contains(permissionName);

        _logger.LogDebug("Permission '{Permission}' check result: {Result}", permissionName, result);

        return result;
    }

    public Task<MultiplePermissionGrantResult> IsGrantedAsync(IReadOnlyCollection<PermissionName> permissionNames)
    {
        return IsGrantedAsync(_principalAccessor.Principal, permissionNames);
    }

    public async Task<MultiplePermissionGrantResult> IsGrantedAsync(
        ClaimsPrincipal principal,
        IReadOnlyCollection<PermissionName> permissionNames)
    {
        var result = new Dictionary<PermissionName, bool>();

        if (principal?.Identity == null || !principal.Identity.IsAuthenticated)
        {
            foreach (var permissionName in permissionNames)
            {
                result[permissionName] = false;
            }

            return new MultiplePermissionGrantResult(result);
        }

        if (IsSuperAdmin(principal))
        {
            foreach (var permissionName in permissionNames)
            {
                result[permissionName] = true;
            }
            return new MultiplePermissionGrantResult(result);
        }

        var permissions = await GetEffectivePermissionsAsync(principal);

        foreach (var permissionName in permissionNames)
        {
            result[permissionName] = permissions.Contains(permissionName);
        }

        return new MultiplePermissionGrantResult(result);
    }

    public async Task CheckAsync(PermissionName permissionName)
    {
        if (!await IsGrantedAsync(permissionName))
        {
            _logger.LogWarning("Permission '{Permission}' denied for user '{UserId}'", permissionName, _currentUser.Id);
            throw new CrestPermissionException(permissionName);
        }
    }

    private static bool IsSuperAdmin(ClaimsPrincipal principal)
    {
        var isSuperAdminClaim = principal.FindFirst("is_super_admin");
        if (isSuperAdminClaim != null)
        {
            return bool.TryParse(isSuperAdminClaim.Value, out var isSuperAdmin) && isSuperAdmin;
        }
        return false;
    }

    private async Task<IReadOnlyList<PermissionName>> GetEffectivePermissionsAsync(ClaimsPrincipal principal)
    {
        var subjectId = SubjectId.From(
            principal.FindFirst(ClaimTypes.NameIdentifier)?.Value
            ?? principal.FindFirst("sub")?.Value);

        if (subjectId is null)
        {
            return Array.Empty<PermissionName>();
        }

        var authenticationProvider = principal.FindFirst(AuthenticationProviderClaimType)?.Value;
        var roleNames = principal.FindAll(ClaimTypes.Role)
            .Concat(principal.FindAll("role"))
            .Select(claim => claim.Value.Trim())
            .Where(roleName => roleName.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        // ICurrentTenant is the single tenant truth: token claims only enter the context through
        // the tenant resolver chain, never as an evaluation-time fallback.
        var tenantId = TenantId.From(_currentTenant.Id);

        if (!string.IsNullOrWhiteSpace(authenticationProvider))
        {
            // Authentication-provider subjects are evaluated exclusively through their provider
            // role keys. A malformed provider claim cannot form provider role keys, so it fails
            // closed with no provider grants inspected.
            var provider = authenticationProvider.Trim();
            if (provider.Contains(':', StringComparison.Ordinal))
            {
                return Array.Empty<PermissionName>();
            }

            var providerRoleKeys = roleNames
                .Select(roleName => new ProviderRoleKey(provider, roleName))
                .Distinct()
                .ToArray();

            return await _permissionGrantManager.GetEffectivePermissionsAsync(
                subjectId.Value, providerRoleKeys, tenantId);
        }

        var roleIds = new List<RoleId>();
        foreach (var roleName in roleNames)
        {
            var roleId = await _permissionRoleResolver.ResolveRoleIdAsync(roleName);
            if (roleId is not null)
            {
                roleIds.Add(roleId.Value);
            }
        }

        return await _permissionGrantManager.GetEffectivePermissionsAsync(
            subjectId.Value, roleIds.Distinct().ToArray(), tenantId);
    }
}
