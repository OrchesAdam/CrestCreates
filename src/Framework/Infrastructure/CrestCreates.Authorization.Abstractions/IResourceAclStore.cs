using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Core.Abstractions.Identity;
using CrestCreates.Domain.Shared.Permissions;

namespace CrestCreates.Authorization.Abstractions;

/// <summary>
/// Evaluation read port for the Acl data scope mode. Returns the visible rows of one tenant for
/// one permission across a set of resource ids of the same type; callers group a batch by
/// resource type instead of issuing one query per resource.
/// </summary>
public interface IResourceAclStore
{
    Task<IReadOnlyList<ResourceAclRecord>> GetEntriesAsync(
        TenantId tenantId,
        ResourceTypeRef resourceType,
        IReadOnlyCollection<ResourceId> resourceIds,
        PermissionName permissionName,
        CancellationToken cancellationToken = default);
}
