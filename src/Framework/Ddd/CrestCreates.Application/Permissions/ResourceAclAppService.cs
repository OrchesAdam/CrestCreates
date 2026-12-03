using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Application.Contracts.DTOs.Permissions;
using CrestCreates.Application.Contracts.Interfaces;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.Core.Abstractions.Identity;
using CrestCreates.Domain.Shared.Attributes;
using CrestCreates.Domain.Shared.Permissions;
using CrestCreates.MultiTenancy.Abstract;

namespace CrestCreates.Application.Permissions;

[CrestService]
public class ResourceAclAppService : IResourceAclAppService
{
    private readonly IResourceAclManager _resourceAclManager;
    private readonly ICurrentTenant _currentTenant;
    private readonly IPermissionChecker _permissionChecker;
    private readonly ICurrentUser _currentUser;

    public ResourceAclAppService(
        IResourceAclManager resourceAclManager,
        ICurrentTenant currentTenant,
        IPermissionChecker permissionChecker,
        ICurrentUser currentUser)
    {
        _resourceAclManager = resourceAclManager;
        _currentTenant = currentTenant;
        _permissionChecker = permissionChecker;
        _currentUser = currentUser;
    }

    public async Task UpsertAsync(ResourceAclChangeDto input, CancellationToken cancellationToken = default)
    {
        await EnsureManageGrantedAsync();
        await EnsureTenantContextAsync();
        var record = CreateRecord(input);
        await _resourceAclManager.UpsertAsync(RequireCurrentTenantId(), record, cancellationToken);
    }

    public async Task RemoveAsync(ResourceAclChangeDto input, CancellationToken cancellationToken = default)
    {
        await EnsureManageGrantedAsync();
        await EnsureTenantContextAsync();
        var record = CreateRecord(input);
        await _resourceAclManager.RemoveAsync(
            RequireCurrentTenantId(), record.Resource, record.PermissionName, record.Subject, cancellationToken);
    }

    public async Task<IReadOnlyList<ResourceAclEntryDto>> GetForResourceAsync(
        string resourceType,
        string resourceId,
        CancellationToken cancellationToken = default)
    {
        await EnsureReadGrantedAsync();
        await EnsureTenantContextAsync();
        var records = await _resourceAclManager.GetForResourceAsync(
            RequireCurrentTenantId(), CreateResource(resourceType, resourceId), cancellationToken);

        return records
            .Select(MapToDto)
            .OrderBy(dto => dto.PermissionName, StringComparer.Ordinal)
            .ThenBy(dto => dto.SubjectKind)
            .ThenBy(dto => dto.SubjectKey, StringComparer.Ordinal)
            .ToArray();
    }

    public async Task<ResourceAclDeleteResultDto> DeleteForResourceAsync(
        string resourceType,
        string resourceId,
        CancellationToken cancellationToken = default)
    {
        await EnsureManageGrantedAsync();
        await EnsureTenantContextAsync();
        var deleted = await _resourceAclManager.DeleteForResourceAsync(
            RequireCurrentTenantId(), CreateResource(resourceType, resourceId), cancellationToken);

        return new ResourceAclDeleteResultDto { DeletedCount = deleted };
    }

    private static ResourceRef CreateResource(string resourceType, string resourceId)
        => new(new ResourceTypeRef(resourceType), ResourceId.FromCanonical(resourceId));

    private static ResourceAclRecord CreateRecord(ResourceAclChangeDto input)
        => new(
            CreateResource(input.ResourceType, input.ResourceId),
            new PermissionName(input.PermissionName),
            SubjectRef.Parse(input.SubjectKind, input.SubjectKey),
            input.Effect);

    private static ResourceAclEntryDto MapToDto(ResourceAclRecord record) => new()
    {
        ResourceType = record.Resource.Type.RequireValue(),
        ResourceId = record.Resource.Id.RequireValue(),
        PermissionName = record.PermissionName.RequireValue(),
        SubjectKind = record.Subject.Kind,
        SubjectKey = record.Subject.CanonicalKey,
        Effect = record.Effect
    };

    private TenantId RequireCurrentTenantId()
    {
        var tenantId = TenantId.From(_currentTenant.Id);
        if (tenantId is null)
        {
            throw new InvalidOperationException("ACL 管理需要租户上下文，宿主上下文不支持");
        }

        return tenantId.Value;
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
}
