using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Application.Contracts.DTOs.Permissions;
using CrestCreates.Application.Contracts.Permissions;
using CrestCreates.Domain.Shared.Attributes;

namespace CrestCreates.Application.Contracts.Interfaces;

/// <summary>
/// Tenant-scoped ACL management surface. All actions require a bound tenant context; the ACL
/// rows themselves are tenant truth and are never managed from the host context.
/// </summary>
public interface IResourceAclAppService
{
    [AppServiceHttpAction(Verb = HttpProjectionVerb.Post, Route = "entries", Kind = HttpProjectionOperationKind.Command,
        Body = HttpProjectionBodyPolicy.Required, Permissions = new[] { PlatformHttpPermissions.ResourceAcls.Manage },
        Context = HttpProjectionContextRequirement.Tenant)]
    Task UpsertAsync(ResourceAclChangeDto input, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(Verb = HttpProjectionVerb.Delete, Route = "entries", Kind = HttpProjectionOperationKind.Command,
        Body = HttpProjectionBodyPolicy.Required, Permissions = new[] { PlatformHttpPermissions.ResourceAcls.Manage },
        Context = HttpProjectionContextRequirement.Tenant)]
    Task RemoveAsync(ResourceAclChangeDto input, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(Verb = HttpProjectionVerb.Get, Route = "entries", Kind = HttpProjectionOperationKind.Query,
        Permissions = new[] { PlatformHttpPermissions.ResourceAcls.Read },
        Context = HttpProjectionContextRequirement.Tenant)]
    Task<IReadOnlyList<ResourceAclEntryDto>> GetForResourceAsync(string resourceType, string resourceId, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(Verb = HttpProjectionVerb.Delete, Route = "by-resource", Kind = HttpProjectionOperationKind.Command,
        Permissions = new[] { PlatformHttpPermissions.ResourceAcls.Manage },
        Context = HttpProjectionContextRequirement.Tenant)]
    Task<ResourceAclDeleteResultDto> DeleteForResourceAsync(string resourceType, string resourceId, CancellationToken cancellationToken = default);
}
