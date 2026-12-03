using CrestCreates.Authorization.Abstractions;
using CrestCreates.Core.Abstractions.Identity;
using CrestCreates.Domain.Permission;
using CrestCreates.Domain.Repositories.Permission;
using CrestCreates.Domain.Shared.Permissions;
using CrestCreates.MultiTenancy.Abstract;

namespace CrestCreates.Authorization;

/// <summary>
/// The single ACL write path. Boundary rules live here, not in handlers: a bound tenant context
/// equal to the target tenant is mandatory (host context rejects), the permission must exist in
/// the frozen catalog, and rows are only addressed through their canonical identity columns.
/// </summary>
public sealed class ResourceAclManager : IResourceAclManager
{
    private readonly IResourceAclRepository _repository;
    private readonly ICurrentTenant _currentTenant;
    private readonly IPermissionDefinitionManager _permissionDefinitions;
    private readonly IResourceAclAuditSink _auditSink;
    private readonly ICurrentUser _currentUser;
    private readonly TimeProvider _timeProvider;

    public ResourceAclManager(
        IResourceAclRepository repository,
        ICurrentTenant currentTenant,
        IPermissionDefinitionManager permissionDefinitions,
        IResourceAclAuditSink auditSink,
        ICurrentUser currentUser,
        TimeProvider timeProvider)
    {
        _repository = repository;
        _currentTenant = currentTenant;
        _permissionDefinitions = permissionDefinitions;
        _auditSink = auditSink;
        _currentUser = currentUser;
        _timeProvider = timeProvider;
    }

    public async Task UpsertAsync(
        TenantId tenantId,
        ResourceAclRecord entry,
        CancellationToken cancellationToken = default)
    {
        EnsureBoundTenant(tenantId);

        if (!_permissionDefinitions.Contains(entry.PermissionName))
        {
            throw ResourceAclValidationException.NotDefined(entry.PermissionName);
        }

        var existing = await _repository.FindAsync(
            tenantId, entry.Resource, entry.PermissionName, entry.Subject, cancellationToken).ConfigureAwait(false);

        if (existing is not null)
        {
            if (existing.Effect == entry.Effect)
            {
                return;
            }

            existing.Effect = entry.Effect;
            await _repository.UpdateAsync(existing, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await _repository.InsertAsync(
                new ResourceAclEntry(
                    Guid.NewGuid(),
                    tenantId,
                    entry.Resource,
                    entry.PermissionName,
                    entry.Subject,
                    entry.Effect),
                cancellationToken).ConfigureAwait(false);
        }

        await _auditSink.RecordAsync(
            BuildAuditEvent(
                ResourceAclAuditEventType.Upserted,
                tenantId,
                entry.Resource,
                entry.PermissionName,
                entry.Subject,
                entry.Effect,
                affectedCount: null),
            cancellationToken).ConfigureAwait(false);
    }

    public async Task RemoveAsync(
        TenantId tenantId,
        ResourceRef resource,
        PermissionName permissionName,
        SubjectRef subject,
        CancellationToken cancellationToken = default)
    {
        EnsureBoundTenant(tenantId);

        var existing = await _repository.FindAsync(
            tenantId, resource, permissionName, subject, cancellationToken).ConfigureAwait(false);
        if (existing is null)
        {
            return;
        }

        await _repository.DeleteAsync(existing, cancellationToken).ConfigureAwait(false);
        await _auditSink.RecordAsync(
            BuildAuditEvent(
                ResourceAclAuditEventType.Removed,
                tenantId,
                resource,
                permissionName,
                subject,
                existing.Effect,
                affectedCount: null),
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ResourceAclRecord>> GetForResourceAsync(
        TenantId tenantId,
        ResourceRef resource,
        CancellationToken cancellationToken = default)
    {
        EnsureBoundTenant(tenantId);

        var rows = await _repository.GetListByResourceAsync(tenantId, resource, cancellationToken).ConfigureAwait(false);
        var records = new ResourceAclRecord[rows.Count];
        for (var index = 0; index < rows.Count; index++)
        {
            records[index] = ResourceAclStore.Map(rows[index]);
        }

        return records;
    }

    public async Task<int> DeleteForResourceAsync(
        TenantId tenantId,
        ResourceRef resource,
        CancellationToken cancellationToken = default)
    {
        EnsureBoundTenant(tenantId);

        var deleted = await _repository.DeleteForResourceAsync(tenantId, resource, cancellationToken).ConfigureAwait(false);
        if (deleted > 0)
        {
            await _auditSink.RecordAsync(
                BuildAuditEvent(
                    ResourceAclAuditEventType.Cleared,
                    tenantId,
                    resource,
                    permissionName: null,
                    subject: null,
                    effect: null,
                    affectedCount: deleted),
                cancellationToken).ConfigureAwait(false);
        }

        return deleted;
    }

    // ACL rows are tenant truth: a host context must switch into the tenant before managing
    // them, and a bound tenant may only manage its own rows - superadmin included.
    private void EnsureBoundTenant(TenantId tenantId)
    {
        if (tenantId.IsEmpty)
        {
            throw ResourceAclValidationException.TenantContextRequired(
                "ACL management requires a non-empty target tenant id.");
        }

        var boundTenantId = TenantId.From(_currentTenant.Id);
        if (boundTenantId is null)
        {
            throw ResourceAclValidationException.TenantContextRequired(
                "ACL management requires a bound tenant context; host context is rejected.");
        }

        if (boundTenantId.Value != tenantId)
        {
            throw ResourceAclValidationException.TenantContextRequired(
                $"ACL target tenant '{tenantId}' does not match the bound tenant context '{boundTenantId}'.");
        }
    }

    private ResourceAclAuditEvent BuildAuditEvent(
        ResourceAclAuditEventType eventType,
        TenantId tenantId,
        ResourceRef resource,
        PermissionName? permissionName,
        SubjectRef? subject,
        ResourceAclEffect? effect,
        int? affectedCount)
        => new()
        {
            EventType = eventType,
            TenantId = tenantId,
            Resource = resource,
            PermissionName = permissionName,
            Subject = subject,
            Effect = effect,
            AffectedCount = affectedCount,
            ActorSubjectId = SubjectId.From(_currentUser.Id),
            OccurredAt = _timeProvider.GetUtcNow()
        };
}
