using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Core.Abstractions.Identity;
using CrestCreates.Domain.Shared.Permissions;

namespace CrestCreates.Authorization.Abstractions;

/// <summary>
/// The single write port for ACL rows. ACL entries are always tenant-scoped: every operation
/// requires a bound tenant context matching the target tenant, host context is rejected, and
/// the permission name must exist in the frozen catalog before any storage operation.
/// </summary>
public interface IResourceAclManager
{
    Task UpsertAsync(
        TenantId tenantId,
        ResourceAclRecord entry,
        CancellationToken cancellationToken = default);

    Task RemoveAsync(
        TenantId tenantId,
        ResourceRef resource,
        PermissionName permissionName,
        SubjectRef subject,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ResourceAclRecord>> GetForResourceAsync(
        TenantId tenantId,
        ResourceRef resource,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Bulk cleanup when a resource is gone. Returns the number of deleted rows.
    /// </summary>
    Task<int> DeleteForResourceAsync(
        TenantId tenantId,
        ResourceRef resource,
        CancellationToken cancellationToken = default);
}
