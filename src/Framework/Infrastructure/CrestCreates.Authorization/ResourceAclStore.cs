using CrestCreates.Authorization.Abstractions;
using CrestCreates.Core.Abstractions.Identity;
using CrestCreates.Domain.Permission;
using CrestCreates.Domain.Repositories.Permission;
using CrestCreates.Domain.Shared.Permissions;

namespace CrestCreates.Authorization;

public sealed class ResourceAclStore : IResourceAclStore
{
    private readonly IResourceAclRepository _repository;

    public ResourceAclStore(IResourceAclRepository repository)
    {
        _repository = repository;
    }

    public async Task<IReadOnlyList<ResourceAclRecord>> GetEntriesAsync(
        TenantId tenantId,
        ResourceTypeRef resourceType,
        IReadOnlyCollection<ResourceId> resourceIds,
        PermissionName permissionName,
        CancellationToken cancellationToken = default)
    {
        var rows = await _repository.GetListForResourcesAsync(
            tenantId, resourceType, resourceIds, permissionName, cancellationToken).ConfigureAwait(false);

        var records = new ResourceAclRecord[rows.Count];
        for (var index = 0; index < rows.Count; index++)
        {
            records[index] = Map(rows[index]);
        }

        return records;
    }

    // The repository only returns canonical rows, so typed reconstruction cannot throw here.
    internal static ResourceAclRecord Map(ResourceAclEntry entry)
        => new(
            new ResourceRef(
                new ResourceTypeRef(entry.ResourceType),
                ResourceId.FromCanonical(entry.ResourceId)),
            new PermissionName(entry.PermissionName),
            SubjectRef.Parse(entry.SubjectKind, entry.SubjectKey),
            entry.Effect);
}
