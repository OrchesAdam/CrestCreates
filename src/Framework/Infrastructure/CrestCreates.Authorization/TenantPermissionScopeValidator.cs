using System;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.Domain.Shared.Permissions;
using CrestCreates.MultiTenancy.Abstract;
using Microsoft.Extensions.Logging;

namespace CrestCreates.Authorization;

public class TenantPermissionScopeValidator
{
    private readonly ICurrentTenant _currentTenant;
    private readonly ICurrentUser _currentUser;
    private readonly ITenantProvider _tenantProvider;
    private readonly ILogger<TenantPermissionScopeValidator> _logger;

    public TenantPermissionScopeValidator(
        ICurrentTenant currentTenant,
        ICurrentUser currentUser,
        ITenantProvider tenantProvider,
        ILogger<TenantPermissionScopeValidator> logger)
    {
        _currentTenant = currentTenant;
        _currentUser = currentUser;
        _tenantProvider = tenantProvider;
        _logger = logger;
    }

    public Task<TenantPermissionScopeValidationResult> ValidateAsync(
        PermissionGrantInfo grant,
        CancellationToken cancellationToken = default)
    {
        var currentTenantId = TenantId.From(_currentTenant.Id);
        var userTenantId = TenantId.From(_currentUser.TenantId);
        if (_currentUser.IsAuthenticated && !_currentUser.IsSuperAdmin &&
            userTenantId != currentTenantId)
        {
            return Task.FromResult(TenantPermissionScopeValidationResult.Denied("当前用户无权访问该租户上下文"));
        }

        if (grant.Scope is not (PermissionGrantScope.Global or PermissionGrantScope.Tenant))
        {
            return Task.FromResult(TenantPermissionScopeValidationResult.Denied("Undefined permission grant scope"));
        }

        if (grant.Scope == PermissionGrantScope.Global)
        {
            if (_currentUser.IsSuperAdmin)
            {
                _logger.LogDebug("超级管理员管理全局权限被允许: {Permission}", grant.PermissionName);
                return Task.FromResult(TenantPermissionScopeValidationResult.Allowed(isSuperAdminOverride: true));
            }

            if (currentTenantId is null)
            {
                return Task.FromResult(TenantPermissionScopeValidationResult.Allowed());
            }

            _logger.LogWarning(
                "租户上下文尝试管理全局权限: 权限 {Permission}，当前租户 {CurrentTenantId}",
                grant.PermissionName,
                currentTenantId);

            return Task.FromResult(TenantPermissionScopeValidationResult.Denied("租户上下文不能管理全局权限"));
        }

        if (grant.TenantId is null || grant.TenantId.Value.IsEmpty)
        {
            return Task.FromResult(TenantPermissionScopeValidationResult.Denied("Tenant-scoped permission requires TenantId"));
        }

        // A bound tenant decides every tenant-scoped write, superadmin included: the target must be
        // the bound tenant itself. Cross-tenant writes only exist in host context, where the directory
        // store is the target and there is no bound tenant to contradict.
        if (currentTenantId is not null)
        {
            if (currentTenantId.Value != grant.TenantId.Value)
            {
                _logger.LogWarning(
                    "租户权限范围校验失败: 权限 {Permission} 的租户 {GrantTenantId} 与当前上下文 {CurrentTenantId} 不匹配",
                    grant.PermissionName,
                    grant.TenantId,
                    currentTenantId);

                return Task.FromResult(TenantPermissionScopeValidationResult.Denied(
                    $"权限 '{grant.PermissionName}' 不属于当前租户"));
            }

            return Task.FromResult(TenantPermissionScopeValidationResult.Allowed());
        }

        if (_currentUser.IsSuperAdmin)
        {
            _logger.LogDebug("超级管理员跨租户权限访问被允许: {Permission}", grant.PermissionName);
            return Task.FromResult(TenantPermissionScopeValidationResult.Allowed(isSuperAdminOverride: true));
        }

        // Host management: the management permission gate is enforced by the calling application
        // service; the scope validator only rejects tenant-to-tenant escalation.
        return Task.FromResult(TenantPermissionScopeValidationResult.Allowed());
    }

    public Task<bool> CanGrantPermissionToTenantAsync(
        TenantId targetTenantId,
        CancellationToken cancellationToken = default)
    {
        if (_currentUser.IsSuperAdmin)
        {
            return Task.FromResult(true);
        }

        var currentTenantId = TenantId.From(_currentTenant.Id);
        if (currentTenantId is null)
        {
            return Task.FromResult(false);
        }

        return Task.FromResult(currentTenantId.Value == targetTenantId);
    }
}

public class TenantPermissionScopeValidationResult
{
    public bool IsAllowed { get; set; }
    public string? FailureReason { get; set; }
    public bool IsSuperAdminOverride { get; set; }

    public static TenantPermissionScopeValidationResult Allowed(bool isSuperAdminOverride = false) => new()
    {
        IsAllowed = true,
        IsSuperAdminOverride = isSuperAdminOverride
    };

    public static TenantPermissionScopeValidationResult Denied(string reason) => new()
    {
        IsAllowed = false,
        FailureReason = reason
    };
}
