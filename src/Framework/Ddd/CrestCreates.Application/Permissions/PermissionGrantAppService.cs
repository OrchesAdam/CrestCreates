using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Application.Contracts.DTOs.Permissions;
using CrestCreates.Application.Contracts.Interfaces;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.Core.Abstractions.Identity;
using CrestCreates.Domain.Permission;
using CrestCreates.Domain.Repositories.Permission;
using CrestCreates.Domain.Shared.Attributes;
using CrestCreates.Domain.Shared.Permissions;
using CrestCreates.MultiTenancy.Abstract;

namespace CrestCreates.Application.Permissions;

[CrestService]
public class PermissionGrantAppService : IPermissionGrantAppService
{
    private readonly IPermissionGrantManager _permissionGrantManager;
    private readonly IPermissionRoleResolver _permissionRoleResolver;
    private readonly IRoleRepository _roleRepository;
    private readonly IUserRepository _userRepository;
    private readonly ICurrentTenant _currentTenant;
    private readonly IPermissionChecker _permissionChecker;
    private readonly ICurrentUser _currentUser;

    public PermissionGrantAppService(
        IPermissionGrantManager permissionGrantManager,
        IPermissionRoleResolver permissionRoleResolver,
        IRoleRepository roleRepository,
        IUserRepository userRepository,
        ICurrentTenant currentTenant,
        IPermissionChecker permissionChecker,
        ICurrentUser currentUser)
    {
        _permissionGrantManager = permissionGrantManager;
        _permissionRoleResolver = permissionRoleResolver;
        _roleRepository = roleRepository;
        _userRepository = userRepository;
        _currentTenant = currentTenant;
        _permissionChecker = permissionChecker;
        _currentUser = currentUser;
    }

    public async Task GrantToUserAsync(
        string userId,
        PermissionGrantChangeDto input,
        CancellationToken cancellationToken = default)
    {
        var grant = CreateGrantInfo(input, SubjectRef.ForUser(new SubjectId(userId)));
        await EnsureManageGrantedAsync();
        await EnsureTenantContextAsync();
        await EnsureTenantSubjectOwnershipAsync(grant, cancellationToken);
        await _permissionGrantManager.GrantAsync(grant, cancellationToken);
    }

    public async Task GrantToRoleAsync(
        string roleName,
        PermissionGrantChangeDto input,
        CancellationToken cancellationToken = default)
    {
        await EnsureManageGrantedAsync();
        await EnsureTenantContextAsync();
        var subject = await ResolveRoleSubjectForManagementAsync(roleName, cancellationToken);
        var grant = CreateGrantInfo(input, subject);
        await EnsureTenantSubjectOwnershipAsync(grant, cancellationToken);
        await _permissionGrantManager.GrantAsync(grant, cancellationToken);
    }

    public async Task RevokeFromUserAsync(
        string userId,
        PermissionGrantChangeDto input,
        CancellationToken cancellationToken = default)
    {
        var grant = CreateGrantInfo(input, SubjectRef.ForUser(new SubjectId(userId)));
        await EnsureManageGrantedAsync();
        await EnsureTenantContextAsync();
        await EnsureTenantSubjectOwnershipAsync(grant, cancellationToken);
        await _permissionGrantManager.RevokeAsync(grant, cancellationToken);
    }

    public async Task RevokeFromRoleAsync(
        string roleName,
        PermissionGrantChangeDto input,
        CancellationToken cancellationToken = default)
    {
        await EnsureManageGrantedAsync();
        await EnsureTenantContextAsync();
        var subject = await ResolveRoleSubjectForManagementAsync(roleName, cancellationToken);
        var grant = CreateGrantInfo(input, subject);
        await EnsureTenantSubjectOwnershipAsync(grant, cancellationToken);
        await _permissionGrantManager.RevokeAsync(grant, cancellationToken);
    }

    public async Task GrantToAuthenticationProviderRoleAsync(
        string providerKey,
        PermissionGrantChangeDto input,
        CancellationToken cancellationToken = default)
    {
        var grant = CreateGrantInfo(input, SubjectRef.ForProviderRole(ProviderRoleKey.Parse(providerKey)));
        await EnsureManageGrantedAsync();
        await EnsureTenantContextAsync();
        await EnsureTenantSubjectOwnershipAsync(grant, cancellationToken);
        await _permissionGrantManager.GrantAsync(grant, cancellationToken);
    }

    public async Task RevokeFromAuthenticationProviderRoleAsync(
        string providerKey,
        PermissionGrantChangeDto input,
        CancellationToken cancellationToken = default)
    {
        var grant = CreateGrantInfo(input, SubjectRef.ForProviderRole(ProviderRoleKey.Parse(providerKey)));
        await EnsureManageGrantedAsync();
        await EnsureTenantContextAsync();
        await EnsureTenantSubjectOwnershipAsync(grant, cancellationToken);
        await _permissionGrantManager.RevokeAsync(grant, cancellationToken);
    }

    public async Task<IReadOnlyList<PermissionGrantDto>> GetAuthenticationProviderRoleGrantsAsync(
        string providerKey,
        CancellationToken cancellationToken = default)
    {
        await EnsureReadGrantedAsync();
        await EnsureTenantContextAsync();
        var grants = await _permissionGrantManager.GetGrantsAsync(
            SubjectRef.ForProviderRole(ProviderRoleKey.Parse(providerKey)),
            cancellationToken);
        return FilterReadableGrants(grants);
    }

    public async Task<IReadOnlyList<PermissionGrantDto>> GetUserGrantsAsync(
        string userId,
        CancellationToken cancellationToken = default)
    {
        await EnsureReadGrantedAsync();
        await EnsureTenantContextAsync();
        await EnsureTenantUserReadableAsync(userId, cancellationToken);

        var grants = await _permissionGrantManager.GetGrantsAsync(
            SubjectRef.ForUser(new SubjectId(userId)),
            cancellationToken);

        return FilterReadableGrants(grants);
    }

    public async Task<IReadOnlyList<PermissionGrantDto>> GetRoleGrantsAsync(
        string roleName,
        CancellationToken cancellationToken = default)
    {
        await EnsureReadGrantedAsync();
        await EnsureTenantContextAsync();

        var subject = await ResolveRoleSubjectForManagementAsync(roleName, cancellationToken);
        var grants = await _permissionGrantManager.GetGrantsAsync(subject, cancellationToken);

        return FilterReadableGrants(grants);
    }

    public async Task<UserEffectivePermissionsDto> GetUserEffectivePermissionsAsync(
        string userId,
        string? tenantId = null,
        CancellationToken cancellationToken = default)
    {
        await EnsureReadGrantedAsync();
        await EnsureTenantContextAsync();

        var currentTenantId = TenantId.From(_currentTenant.Id);
        var effectiveTenantId = TenantId.From(tenantId) ?? currentTenantId;
        if (currentTenantId is not null && currentTenantId.Value != effectiveTenantId)
        {
            throw new InvalidOperationException("租户上下文只能读取本租户的有效权限");
        }

        if (!string.IsNullOrWhiteSpace(_currentUser.FindClaimValue(AuthenticationProviderClaimTypes.AuthenticationProvider)))
        {
            throw new InvalidOperationException("Authentication provider subjects must use the current-principal effective-permission endpoint.");
        }

        await EnsureTenantUserReadableAsync(userId, cancellationToken);

        return await GetEffectivePermissionsAsync(userId, effectiveTenantId, cancellationToken);
    }

    public async Task<UserEffectivePermissionsDto> GetMyEffectivePermissionsAsync(CancellationToken cancellationToken = default)
    {
        if (!_currentUser.IsAuthenticated || string.IsNullOrWhiteSpace(_currentUser.Id))
            throw new UnauthorizedAccessException();

        var tenantId = TenantId.From(_currentTenant.Id);
        if (TenantId.From(_currentUser.TenantId) != tenantId)
            throw new UnauthorizedAccessException();

        if (SubjectId.From(_currentUser.Id) is not { } subjectId)
            throw new UnauthorizedAccessException();

        var authenticationProvider = _currentUser.FindClaimValue(AuthenticationProviderClaimTypes.AuthenticationProvider);
        IReadOnlyList<PermissionName> permissions;
        if (string.IsNullOrWhiteSpace(authenticationProvider))
        {
            var roleIds = await ResolveRoleIdsAsync(_currentUser.Roles, cancellationToken);
            permissions = await _permissionGrantManager.GetEffectivePermissionsAsync(
                subjectId, roleIds, tenantId, cancellationToken);
        }
        else
        {
            var provider = authenticationProvider.Trim();
            if (provider.Contains(':', StringComparison.Ordinal))
            {
                throw new UnauthorizedAccessException();
            }

            var providerRoleKeys = _currentUser.Roles
                .Select(roleName => roleName.Trim())
                .Where(roleName => roleName.Length > 0)
                .Distinct(StringComparer.Ordinal)
                .Select(roleName => new ProviderRoleKey(provider, roleName))
                .Distinct()
                .ToArray();

            permissions = await _permissionGrantManager.GetEffectivePermissionsAsync(
                subjectId, providerRoleKeys, tenantId, cancellationToken);
        }

        return new UserEffectivePermissionsDto
        {
            UserId = subjectId.Value!,
            TenantId = tenantId?.Value,
            Permissions = permissions.Select(permissionName => permissionName.RequireValue()).ToArray()
        };
    }

    private async Task<UserEffectivePermissionsDto> GetEffectivePermissionsAsync(
        string userId,
        TenantId? effectiveTenantId,
        CancellationToken cancellationToken)
    {
        var subjectId = SubjectId.From(userId);
        if (subjectId is null)
        {
            return new UserEffectivePermissionsDto
            {
                UserId = userId,
                TenantId = effectiveTenantId?.Value,
                Permissions = Array.Empty<string>()
            };
        }

        var roleIds = await GetRoleIdsAsync(subjectId.Value, effectiveTenantId, cancellationToken);
        var permissions = await _permissionGrantManager.GetEffectivePermissionsAsync(
            subjectId.Value,
            roleIds,
            effectiveTenantId,
            cancellationToken);

        return new UserEffectivePermissionsDto
        {
            UserId = subjectId.Value.Value!,
            TenantId = effectiveTenantId?.Value,
            Permissions = permissions.Select(permissionName => permissionName.RequireValue()).ToArray()
        };
    }

    private async Task<IReadOnlyList<RoleId>> GetRoleIdsAsync(
        SubjectId subjectId,
        TenantId? tenantId,
        CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(subjectId.Value, out var parsedUserId))
        {
            return Array.Empty<RoleId>();
        }

        var roles = await _roleRepository.GetByUserIdAsync(parsedUserId, cancellationToken);
        return roles
            .Where(role => tenantId is null || TenantId.From(role.TenantId) == tenantId)
            .Select(role => new RoleId(role.Id))
            .Distinct()
            .ToArray();
    }

    private async Task<IReadOnlyList<RoleId>> ResolveRoleIdsAsync(
        IReadOnlyCollection<string> roleNames,
        CancellationToken cancellationToken)
    {
        var roleIds = new List<RoleId>();
        foreach (var roleName in roleNames)
        {
            var roleId = await _permissionRoleResolver.ResolveRoleIdAsync(roleName, cancellationToken);
            if (roleId is not null)
            {
                roleIds.Add(roleId.Value);
            }
        }

        return roleIds.Distinct().ToArray();
    }

    /// <summary>
    /// Management resolution: operators must still be able to inspect and revoke grants of a role
    /// that has since been deactivated, so active state is not required here. The row is
    /// re-verified with ordinal name and tenant identity because database collations can match
    /// differently-cased names. Evaluation keeps using <see cref="IPermissionRoleResolver"/>,
    /// which stays active-only.
    /// </summary>
    private async Task<SubjectRef> ResolveRoleSubjectForManagementAsync(
        string roleName,
        CancellationToken cancellationToken)
    {
        var normalizedRoleName = roleName?.Trim() ?? string.Empty;
        if (normalizedRoleName.Length == 0)
        {
            throw new InvalidOperationException("角色名称不能为空");
        }

        var currentTenantId = TenantId.From(_currentTenant.Id);
        if (currentTenantId is null)
        {
            throw new InvalidOperationException(
                $"角色 '{normalizedRoleName}' 不能解析为角色授权主体：角色授权需要租户上下文");
        }

        var role = await _roleRepository.FindByNameAsync(
            normalizedRoleName, currentTenantId.Value.RequireValue(), cancellationToken);
        if (role is null ||
            !string.Equals(role.Name, normalizedRoleName, StringComparison.Ordinal) ||
            TenantId.From(role.TenantId) != currentTenantId)
        {
            throw new InvalidOperationException($"角色 '{normalizedRoleName}' 不属于当前租户，不能访问其授权");
        }

        return SubjectRef.ForRole(new RoleId(role.Id));
    }

    private async Task EnsureManageGrantedAsync()
    {
        await _permissionChecker.CheckAsync(PermissionManagementPermissions.Manage);
    }

    private async Task EnsureReadGrantedAsync()
    {
        await _permissionChecker.CheckAsync(PermissionManagementPermissions.Read);
    }

    private Task EnsureTenantContextAsync()
    {
        if (!_currentUser.IsAuthenticated || _currentUser.IsSuperAdmin)
        {
            return Task.CompletedTask;
        }

        if (TenantId.From(_currentTenant.Id) != TenantId.From(_currentUser.TenantId))
        {
            throw new UnauthorizedAccessException("当前用户无权访问该租户上下文");
        }

        return Task.CompletedTask;
    }

    private async Task EnsureTenantSubjectOwnershipAsync(
        PermissionGrantInfo grant,
        CancellationToken cancellationToken)
    {
        var currentTenantId = TenantId.From(_currentTenant.Id);
        if (currentTenantId is null)
        {
            // Host-global scope decisions belong to TenantPermissionScopeValidator in the manager;
            // user subjects must still exist in the directory.
            if (grant.Subject.Kind == PermissionGrantProviderType.User &&
                await FindHostUserAsync(grant.Subject.UserSubject, cancellationToken) is null)
            {
                throw new InvalidOperationException(
                    $"用户 '{grant.Subject.CanonicalKey}' 不存在，不能变更其权限");
            }

            return;
        }

        if (grant.Scope != PermissionGrantScope.Tenant)
        {
            return;
        }

        if (grant.TenantId is null || grant.TenantId.Value.Value != currentTenantId.Value)
        {
            // The request is bound to the current tenant's database; writing another tenant's grant
            // would target that database and silently miss the intended row.
            throw new InvalidOperationException(
                $"租户 '{grant.TenantId}' 的授权只能在该租户上下文中变更，当前上下文为租户 '{currentTenantId}'");
        }

        if (grant.Subject.Kind == PermissionGrantProviderType.User)
        {
            var user = await FindTenantUserAsync(grant.Subject.UserSubject, currentTenantId.Value, cancellationToken);
            if (user is null)
            {
                throw new InvalidOperationException(
                    $"用户 '{grant.Subject.CanonicalKey}' 不属于租户 '{grant.TenantId}'，不能变更其权限");
            }
        }
        else if (grant.Subject.Kind != PermissionGrantProviderType.Role &&
                 grant.Subject.Kind != PermissionGrantProviderType.AuthenticationProviderRole)
        {
            throw new InvalidOperationException("Unsupported permission grant provider type.");
        }
    }

    private async Task EnsureTenantUserReadableAsync(string userId, CancellationToken cancellationToken)
    {
        var currentTenantId = TenantId.From(_currentTenant.Id);
        if (currentTenantId is null)
        {
            return;
        }

        var subjectId = SubjectId.From(userId);
        if (subjectId is null)
        {
            throw new InvalidOperationException($"用户 '{userId}' 不属于当前租户，不能读取其权限");
        }

        var user = await FindTenantUserAsync(subjectId.Value, currentTenantId.Value, cancellationToken);
        if (user is null)
        {
            throw new InvalidOperationException($"用户 '{userId}' 不属于当前租户，不能读取其权限");
        }
    }

    private async Task<User?> FindHostUserAsync(
        SubjectId subjectId,
        CancellationToken cancellationToken)
    {
        // Host-context management targets directory identities; the tenant data filter would
        // hide every user (currentTenant.Id is null), so existence must come from the
        // unfiltered directory record.
        return Guid.TryParse(subjectId.Value, out var parsedUserId)
            ? await _userRepository.FindIdentityRecordAsync(parsedUserId, cancellationToken)
            : null;
    }

    private async Task<User?> FindTenantUserAsync(
        SubjectId subjectId,
        TenantId tenantId,
        CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(subjectId.Value, out var parsedUserId))
        {
            return null;
        }

        var user = await _userRepository.GetAsync(parsedUserId, cancellationToken);
        return user is not null &&
               TenantId.From(user.TenantId) == tenantId
            ? user
            : null;
    }

    private static PermissionGrantInfo CreateGrantInfo(
        PermissionGrantChangeDto input,
        SubjectRef subject)
    {
        var tenantId = input.Scope == PermissionGrantScope.Global ? null : TenantId.From(input.TenantId);
        if (input.Scope == PermissionGrantScope.Tenant && tenantId is null)
        {
            throw new InvalidOperationException("Scope 为 Tenant 时必须提供 TenantId");
        }

        return new PermissionGrantInfo
        {
            PermissionName = new PermissionName(input.PermissionName),
            Subject = subject,
            Scope = input.Scope,
            TenantId = tenantId,
            ExpiresAt = input.ExpiresAt
        };
    }

    private IReadOnlyList<PermissionGrantDto> FilterReadableGrants(IEnumerable<PermissionGrantInfo> grants)
    {
        var currentTenantId = TenantId.From(_currentTenant.Id);
        return grants
            .Where(grant => currentTenantId is null ||
                            grant.Scope == PermissionGrantScope.Global ||
                            (grant.TenantId is not null && grant.TenantId.Value == currentTenantId.Value))
            .Select(MapToDto)
            .DistinctBy(grant => (grant.PermissionName, grant.ProviderType, grant.ProviderKey, grant.Scope, grant.TenantId))
            .ToArray();
    }

    private static PermissionGrantDto MapToDto(PermissionGrantInfo grant)
    {
        return new PermissionGrantDto
        {
            PermissionName = grant.PermissionName.RequireValue(),
            ProviderType = grant.Subject.Kind,
            ProviderKey = grant.Subject.CanonicalKey,
            Scope = grant.Scope,
            TenantId = grant.TenantId?.Value,
            ExpiresAt = grant.ExpiresAt
        };
    }
}
