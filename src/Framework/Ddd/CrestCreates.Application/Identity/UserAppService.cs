using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Application.Contracts.DTOs.Identity;
using CrestCreates.Application.Contracts.Interfaces;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.Security.Abstractions;
using CrestCreates.Domain.Features;
using CrestCreates.Domain.Permission;
using CrestCreates.Domain.Repositories.Permission;
using CrestCreates.Domain.Shared.Attributes;
using CrestCreates.MultiTenancy.Abstract;

namespace CrestCreates.Application.Identity;

[CrestService]
public class UserAppService : IUserAppService
{
    private readonly IUserRepository _userRepository;
    private readonly IRoleRepository _roleRepository;
    private readonly IUserRoleRepository _userRoleRepository;
    private readonly IPasswordHasher _passwordHasher;
    private readonly IPasswordPolicyValidator _passwordPolicyValidator;
    private readonly ICurrentTenant _currentTenant;
    private readonly ITenantProvider _tenantProvider;
    private readonly ICurrentUser _currentUser;
    private readonly IFeatureChecker _featureChecker;
    private readonly IIdentitySecurityLogWriter _securityLogWriter;
    private readonly IPermissionChecker _permissionChecker;

    public UserAppService(
        IUserRepository userRepository,
        IRoleRepository roleRepository,
        IUserRoleRepository userRoleRepository,
        IPasswordHasher passwordHasher,
        IPasswordPolicyValidator passwordPolicyValidator,
        ICurrentTenant currentTenant,
        ITenantProvider tenantProvider,
        ICurrentUser currentUser,
        IFeatureChecker featureChecker,
        IIdentitySecurityLogWriter securityLogWriter,
        IPermissionChecker permissionChecker)
    {
        _userRepository = userRepository;
        _roleRepository = roleRepository;
        _userRoleRepository = userRoleRepository;
        _passwordHasher = passwordHasher;
        _passwordPolicyValidator = passwordPolicyValidator;
        _currentTenant = currentTenant;
        _tenantProvider = tenantProvider;
        _currentUser = currentUser;
        _featureChecker = featureChecker;
        _securityLogWriter = securityLogWriter;
        _permissionChecker = permissionChecker;
    }

    public async Task<IdentityUserDto> CreateAsync(
        CreateIdentityUserDto input,
        CancellationToken cancellationToken = default)
    {
        await EnsureManageGrantedAsync();
        var requestedTenantId = NormalizeRequired(input.TenantId, nameof(input.TenantId));
        EnsureTenantOperable(requestedTenantId);
        await EnsureSuperAdminChangeAllowedAsync(input.IsSuperAdmin);

        if (!await _featureChecker.IsEnabledAsync("Identity.UserCreationEnabled", cancellationToken))
        {
            throw new InvalidOperationException("用户创建功能已禁用");
        }

        var tenant = await _tenantProvider.GetTenantAsync(requestedTenantId, cancellationToken);
        if (tenant is null || !string.Equals(tenant.Id, requestedTenantId, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"租户 ID '{requestedTenantId}' 无效或不可用");
        }

        var tenantId = tenant.Id;
        var userName = NormalizeRequired(input.UserName, nameof(input.UserName));
        var email = NormalizeRequired(input.Email, nameof(input.Email));

        await EnsureUserNameAvailableAsync(userName, tenantId, cancellationToken);
        await EnsureEmailAvailableAsync(email, tenantId, null, cancellationToken);
        _passwordPolicyValidator.Validate(input.Password);

        var user = new User(Guid.NewGuid(), userName, email, tenantId)
        {
            PasswordHash = _passwordHasher.HashPassword(input.Password),
            Phone = string.IsNullOrWhiteSpace(input.Phone) ? null : input.Phone.Trim(),
            OrganizationId = input.OrganizationId,
            IsActive = true,
            IsSuperAdmin = input.IsSuperAdmin,
            CreationTime = DateTime.UtcNow,
            LastPasswordChangeTime = DateTime.UtcNow
        };

        await _userRepository.InsertAsync(user, cancellationToken);
        await _securityLogWriter.WriteAsync(
            user.Id, user.UserName, user.TenantId, "CreateUser", true,
            cancellationToken: cancellationToken);
        return MapToDto(user);
    }

    public async Task<IdentityUserDto?> GetAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        await EnsureReadGrantedAsync();
        var user = await _userRepository.GetAsync(userId, cancellationToken);
        if (user == null)
        {
            return null;
        }

        EnsureTenantOperable(user.TenantId);
        return MapToDto(user);
    }

    public async Task<IReadOnlyList<IdentityUserDto>> GetListAsync(
        string? tenantId = null,
        CancellationToken cancellationToken = default)
    {
        await EnsureReadGrantedAsync();
        var requestedTenantId = Normalize(tenantId);
        if (requestedTenantId is not null)
        {
            EnsureTenantOperable(requestedTenantId);
        }

        var effectiveTenantId = requestedTenantId ?? Normalize(_currentTenant.Id);
        var users = string.IsNullOrWhiteSpace(effectiveTenantId)
            ? await _userRepository.GetListAsync(cancellationToken)
            : await _userRepository.GetListAsync(user => user.TenantId == effectiveTenantId, cancellationToken);

        var userIds = users.Select(user => user.Id).ToArray();
        var roleLinks = userIds.Length == 0
            ? new List<UserRole>()
            : await _userRoleRepository.GetListAsync(link => userIds.Contains(link.UserId), cancellationToken);
        var roleIds = roleLinks.Select(link => link.RoleId).Distinct().ToArray();
        var roles = roleIds.Length == 0
            ? new List<Role>()
            : await _roleRepository.GetListAsync(role => roleIds.Contains(role.Id), cancellationToken);
        var roleNames = roles.ToDictionary(role => role.Id, role => role.Name);
        var rolesByUser = roleLinks
            .GroupBy(link => link.UserId)
            .ToDictionary(
                group => group.Key,
                group => (IReadOnlyList<string>)group
                    .Select(link => roleNames.GetValueOrDefault(link.RoleId))
                    .Where(name => !string.IsNullOrWhiteSpace(name))
                    .Select(name => name!)
                    .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                    .ToArray());

        return users
            .OrderBy(user => user.UserName, StringComparer.OrdinalIgnoreCase)
            .Select(user =>
            {
                var dto = MapToDto(user);
                if (rolesByUser.TryGetValue(user.Id, out var names))
                {
                    dto.Roles = names;
                }
                return dto;
            })
            .ToArray();
    }

    public async Task<IdentityUserDto> UpdateAsync(
        Guid userId,
        UpdateIdentityUserDto input,
        CancellationToken cancellationToken = default)
    {
        await EnsureManageGrantedAsync();
        var user = await _userRepository.GetAsync(userId, cancellationToken)
                   ?? throw new InvalidOperationException($"用户 '{userId}' 不存在");

        EnsureTenantOperable(user.TenantId);
        await EnsureSuperAdminChangeAllowedAsync(user.IsSuperAdmin || input.IsSuperAdmin);

        var email = NormalizeRequired(input.Email, nameof(input.Email));
        await EnsureEmailAvailableAsync(email, user.TenantId, user.Id, cancellationToken);

        user.Email = email;
        user.Phone = string.IsNullOrWhiteSpace(input.Phone) ? null : input.Phone.Trim();
        user.OrganizationId = input.OrganizationId;
        user.IsSuperAdmin = input.IsSuperAdmin;
        user.LastModificationTime = DateTime.UtcNow;

        await _userRepository.UpdateAsync(user, cancellationToken);
        return MapToDto(user);
    }

    public async Task SetActiveAsync(Guid userId, bool isActive, CancellationToken cancellationToken = default)
    {
        await EnsureManageGrantedAsync();
        var user = await _userRepository.GetAsync(userId, cancellationToken)
                   ?? throw new InvalidOperationException($"用户 '{userId}' 不存在");

        EnsureTenantOperable(user.TenantId);
        await EnsureSuperAdminChangeAllowedAsync(user.IsSuperAdmin);

        user.IsActive = isActive;
        user.LastModificationTime = DateTime.UtcNow;
        await _userRepository.UpdateAsync(user, cancellationToken);

        await _securityLogWriter.WriteAsync(
            userId, user.UserName, user.TenantId, "SetActiveUser", true,
            $"User {(isActive ? "enabled" : "disabled")}", cancellationToken);
    }

    public async Task ChangePasswordAsync(
        Guid userId,
        ChangeIdentityPasswordDto input,
        CancellationToken cancellationToken = default)
    {
        var isSelf = IsCurrentUser(userId);
        if (isSelf)
        {
            RequireAuthenticated();
        }
        else
        {
            await EnsureManageGrantedAsync();
        }

        var user = await _userRepository.GetAsync(userId, cancellationToken)
                   ?? throw new InvalidOperationException($"用户 '{userId}' 不存在");

        if (!isSelf)
        {
            EnsureTenantOperable(user.TenantId);
            await EnsureSuperAdminChangeAllowedAsync(user.IsSuperAdmin);
        }

        // Self-service keeps the current-password proof; a scoped manager performs a reset.
        if (isSelf &&
            (string.IsNullOrWhiteSpace(user.PasswordHash) ||
             !_passwordHasher.VerifyPassword(user.PasswordHash, input.CurrentPassword)))
        {
            throw new UnauthorizedAccessException("当前密码错误");
        }

        _passwordPolicyValidator.Validate(input.NewPassword);
        user.PasswordHash = _passwordHasher.HashPassword(input.NewPassword);
        user.AccessFailedCount = 0;
        user.LockoutEndTime = null;
        user.LastPasswordChangeTime = DateTime.UtcNow;
        user.LastModificationTime = DateTime.UtcNow;

        await _userRepository.UpdateAsync(user, cancellationToken);
        await _securityLogWriter.WriteAsync(
            userId, user.UserName, user.TenantId, "ChangePassword", true,
            cancellationToken: cancellationToken);
    }

    public async Task AssignRoleAsync(Guid userId, Guid roleId, CancellationToken cancellationToken = default)
    {
        await EnsureManageGrantedAsync();
        var user = await _userRepository.GetAsync(userId, cancellationToken)
                   ?? throw new InvalidOperationException($"用户 '{userId}' 不存在");
        EnsureTenantOperable(user.TenantId);

        var role = await _roleRepository.GetAsync(roleId, cancellationToken)
                   ?? throw new InvalidOperationException($"角色 '{roleId}' 不存在");

        if (!string.Equals(user.TenantId, role.TenantId, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("用户和角色不属于同一个租户");
        }

        var existingLink = await _userRoleRepository.FindAsync(userId, roleId, cancellationToken);
        if (existingLink != null)
        {
            return;
        }

        await _userRoleRepository.InsertAsync(
            new UserRole(Guid.NewGuid(), userId, roleId, user.TenantId),
            cancellationToken);
    }

    public async Task RemoveRoleAsync(Guid userId, Guid roleId, CancellationToken cancellationToken = default)
    {
        await EnsureManageGrantedAsync();
        var user = await _userRepository.GetAsync(userId, cancellationToken)
                   ?? throw new InvalidOperationException($"用户 '{userId}' 不存在");
        EnsureTenantOperable(user.TenantId);

        var existingLink = await _userRoleRepository.FindAsync(userId, roleId, cancellationToken);
        if (existingLink == null)
        {
            return;
        }

        await _userRoleRepository.DeleteAsync(existingLink, cancellationToken);
    }

    public async Task<IReadOnlyList<IdentityUserRoleDto>> GetRolesAsync(
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        await EnsureReadGrantedAsync();
        var user = await _userRepository.GetAsync(userId, cancellationToken)
                   ?? throw new InvalidOperationException($"用户 '{userId}' 不存在");
        EnsureTenantOperable(user.TenantId);

        var roles = await _roleRepository.GetByUserIdAsync(userId, cancellationToken);
        return roles
            .Select(role => new IdentityUserRoleDto
            {
                RoleId = role.Id,
                RoleName = role.Name,
                DisplayName = role.DisplayName
            })
            .ToArray();
    }

    private async Task EnsureReadGrantedAsync()
    {
        await _permissionChecker.CheckAsync(IdentityManagementPermissions.UsersRead).ConfigureAwait(false);
    }

    private async Task EnsureManageGrantedAsync()
    {
        await _permissionChecker.CheckAsync(IdentityManagementPermissions.UsersManage).ConfigureAwait(false);
    }

    private async Task EnsureSuperAdminChangeAllowedAsync(bool touchesSuperAdmin)
    {
        if (!touchesSuperAdmin)
        {
            return;
        }

        if (!_currentUser.IsSuperAdmin && !string.IsNullOrWhiteSpace(_currentTenant.Id))
        {
            throw new InvalidOperationException("SuperAdmin 变更只能在 host 上下文执行");
        }

        await _permissionChecker.CheckAsync(IdentityManagementPermissions.UsersManageSuperAdmin)
            .ConfigureAwait(false);
    }

    private void EnsureTenantOperable(string targetTenantId)
    {
        if (_currentUser.IsSuperAdmin)
        {
            return;
        }

        var currentTenantId = Normalize(_currentTenant.Id);
        if (currentTenantId is null)
        {
            return;
        }

        if (!string.Equals(currentTenantId, Normalize(targetTenantId), StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("租户上下文只能管理本租户用户");
        }
    }

    private void RequireAuthenticated()
    {
        if (!_currentUser.IsAuthenticated || string.IsNullOrWhiteSpace(_currentUser.Id))
        {
            throw new UnauthorizedAccessException("当前用户上下文不存在");
        }
    }

    private bool IsCurrentUser(Guid userId)
    {
        return Guid.TryParse(_currentUser.Id, out var callerId) && callerId == userId;
    }

    private static string? Normalize(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    private async Task EnsureUserNameAvailableAsync(
        string userName,
        string tenantId,
        CancellationToken cancellationToken)
    {
        var existingUser = await _userRepository.GetAsync(
            user => user.UserName == userName && user.TenantId == tenantId,
            cancellationToken);

        if (existingUser != null)
        {
            throw new InvalidOperationException($"用户名 '{userName}' 已存在");
        }
    }

    private async Task EnsureEmailAvailableAsync(
        string email,
        string tenantId,
        Guid? currentUserId,
        CancellationToken cancellationToken)
    {
        var existingUser = await _userRepository.GetAsync(
            user => user.Email == email && user.TenantId == tenantId,
            cancellationToken);

        if (existingUser != null && (!currentUserId.HasValue || existingUser.Id != currentUserId.Value))
        {
            throw new InvalidOperationException($"邮箱 '{email}' 已存在");
        }
    }

    private static IdentityUserDto MapToDto(User user)
    {
        return new IdentityUserDto
        {
            Id = user.Id,
            UserName = user.UserName,
            Email = user.Email,
            Phone = user.Phone,
            TenantId = user.TenantId,
            OrganizationId = user.OrganizationId,
            IsActive = user.IsActive,
            IsSuperAdmin = user.IsSuperAdmin,
            AccessFailedCount = user.AccessFailedCount,
            IsLockedOut = user.LockoutEndTime.HasValue && user.LockoutEndTime.Value > DateTime.UtcNow,
            LockoutEndTime = user.LockoutEndTime
        };
    }

    private static string NormalizeRequired(string? value, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException("参数不能为空", parameterName);
        }

        return value.Trim();
    }
}
