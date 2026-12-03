using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Application.Contracts.DTOs.Permissions;
using CrestCreates.Application.Contracts.Permissions;
using CrestCreates.Domain.Shared.Attributes;

namespace CrestCreates.Application.Contracts.Interfaces;

/// <summary>
/// Read-only management view of the frozen permission catalog (the single assignable-name truth).
/// The catalog never participates in authorization decisions; this surface only serves UI/operators.
/// </summary>
public interface IPermissionCatalogAppService
{
    [AppServiceHttpAction(Verb = HttpProjectionVerb.Get, Route = "", Kind = HttpProjectionOperationKind.Query,
        Permissions = new[] { PlatformHttpPermissions.PermissionGrants.Read })]
    Task<IReadOnlyList<PermissionCatalogGroupDto>> GetCatalogAsync(CancellationToken cancellationToken = default);
}
