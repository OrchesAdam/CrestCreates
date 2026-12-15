using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Application.Contracts.DTOs.Organization;
using CrestCreates.Application.Contracts.Permissions;
using CrestCreates.Domain.Shared.Attributes;

namespace CrestCreates.Application.Contracts.Interfaces;

public interface IOrganizationAppService
{
    [AppServiceHttpAction(Verb = HttpProjectionVerb.Get, Route = "units", Kind = HttpProjectionOperationKind.Query,
        Permissions = new[] { PlatformHttpPermissions.Organization.Read })]
    Task<IReadOnlyList<OrganizationUnitDto>> GetUnitsAsync(CancellationToken cancellationToken = default);

    [AppServiceHttpAction(Verb = HttpProjectionVerb.Post, Route = "units", Kind = HttpProjectionOperationKind.Command,
        Body = HttpProjectionBodyPolicy.Required, Permissions = new[] { PlatformHttpPermissions.Organization.Manage })]
    Task<OrganizationUnitDto> CreateUnitAsync(CreateOrganizationUnitDto input, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(Verb = HttpProjectionVerb.Put, Route = "units/{unitId}", Kind = HttpProjectionOperationKind.Command,
        Body = HttpProjectionBodyPolicy.Required, Permissions = new[] { PlatformHttpPermissions.Organization.Manage })]
    Task<OrganizationUnitDto> UpdateUnitAsync(string unitId, UpdateOrganizationUnitDto input, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(Verb = HttpProjectionVerb.Patch, Route = "units/{unitId}/active", Kind = HttpProjectionOperationKind.Command,
        Permissions = new[] { PlatformHttpPermissions.Organization.Manage })]
    Task SetUnitActiveAsync(string unitId, bool isActive, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(Verb = HttpProjectionVerb.Get, Route = "positions", Kind = HttpProjectionOperationKind.Query,
        Permissions = new[] { PlatformHttpPermissions.Organization.Read })]
    Task<IReadOnlyList<PositionDto>> GetPositionsAsync(CancellationToken cancellationToken = default);

    [AppServiceHttpAction(Verb = HttpProjectionVerb.Post, Route = "positions", Kind = HttpProjectionOperationKind.Command,
        Body = HttpProjectionBodyPolicy.Required, Permissions = new[] { PlatformHttpPermissions.Organization.Manage })]
    Task<PositionDto> CreatePositionAsync(CreatePositionDto input, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(Verb = HttpProjectionVerb.Put, Route = "positions/{positionId}", Kind = HttpProjectionOperationKind.Command,
        Body = HttpProjectionBodyPolicy.Required, Permissions = new[] { PlatformHttpPermissions.Organization.Manage })]
    Task<PositionDto> UpdatePositionAsync(string positionId, UpdatePositionDto input, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(Verb = HttpProjectionVerb.Patch, Route = "positions/{positionId}/active", Kind = HttpProjectionOperationKind.Command,
        Permissions = new[] { PlatformHttpPermissions.Organization.Manage })]
    Task SetPositionActiveAsync(string positionId, bool isActive, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(Verb = HttpProjectionVerb.Get, Route = "memberships", Kind = HttpProjectionOperationKind.Query,
        Permissions = new[] { PlatformHttpPermissions.Organization.Read })]
    Task<IReadOnlyList<OrganizationMembershipDto>> GetMembershipsAsync(
        string? userId = null, string? organizationUnitId = null, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(Verb = HttpProjectionVerb.Post, Route = "memberships", Kind = HttpProjectionOperationKind.Command,
        Body = HttpProjectionBodyPolicy.Required, Permissions = new[] { PlatformHttpPermissions.Organization.Manage })]
    Task<OrganizationMembershipDto> AssignMembershipAsync(AssignOrganizationMembershipDto input, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(Verb = HttpProjectionVerb.Delete, Route = "memberships/{membershipId}", Kind = HttpProjectionOperationKind.Command,
        Permissions = new[] { PlatformHttpPermissions.Organization.Manage })]
    Task RemoveMembershipAsync(string membershipId, string userId, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(Verb = HttpProjectionVerb.Get, Route = "users/{userId}/context", Kind = HttpProjectionOperationKind.Query,
        Permissions = new[] { PlatformHttpPermissions.Organization.Read })]
    Task<OrganizationUserContextDto> GetUserContextAsync(string userId, CancellationToken cancellationToken = default);
}
