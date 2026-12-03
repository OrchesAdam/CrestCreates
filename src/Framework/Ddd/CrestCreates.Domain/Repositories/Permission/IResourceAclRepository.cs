using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Core.Abstractions.Identity;
using CrestCreates.Domain.Permission;
using CrestCreates.Domain.Shared.Permissions;

namespace CrestCreates.Domain.Repositories.Permission;

public interface IResourceAclRepository : ICrestRepositoryBase<ResourceAclEntry, Guid>
{
    /// <summary>
    /// Evaluation read: the rows of one tenant that grant or deny one permission on a set of
    /// resource ids of the same type. One query per resource-type group feeds a whole batch.
    /// </summary>
    Task<List<ResourceAclEntry>> GetListForResourcesAsync(
        TenantId tenantId,
        ResourceTypeRef resourceType,
        IReadOnlyCollection<ResourceId> resourceIds,
        PermissionName permissionName,
        CancellationToken cancellationToken = default);

    /// <summary>Management read: every visible row of one tenant for a single resource.</summary>
    Task<List<ResourceAclEntry>> GetListByResourceAsync(
        TenantId tenantId,
        ResourceRef resource,
        CancellationToken cancellationToken = default);

    Task<ResourceAclEntry?> FindAsync(
        TenantId tenantId,
        ResourceRef resource,
        PermissionName permissionName,
        SubjectRef subject,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Bulk cleanup when a resource is gone. Removes every row addressed by the tenant/resource
    /// identity columns, including rows whose subject columns are not canonical, and returns the
    /// number of deleted rows.
    /// </summary>
    Task<int> DeleteForResourceAsync(
        TenantId tenantId,
        ResourceRef resource,
        CancellationToken cancellationToken = default);
}
