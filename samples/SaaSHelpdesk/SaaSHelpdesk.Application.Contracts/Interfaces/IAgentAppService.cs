using System;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Application.Contracts.Permissions;
using CrestCreates.Domain.Shared.Attributes;
using SaaSHelpdesk.Application.Contracts.DTOs;
using SaaSHelpdesk.Domain.Shared.Permissions;

namespace SaaSHelpdesk.Application.Contracts.Interfaces;

public interface IAgentAppService
{
    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Post,
        Route = "",
        Kind = HttpProjectionOperationKind.Command,
        Body = HttpProjectionBodyPolicy.Required,
        Permissions = new[] { HelpdeskPermissions.Agents.Create, PlatformHttpPermissions.Users.Manage },
        RequiresValidator = true,
        Context = HttpProjectionContextRequirement.Tenant)]
    Task<IdentityUserDto> CreateAsync(CreateAgentDto input, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Get,
        Route = "{id}",
        Kind = HttpProjectionOperationKind.Query,
        Permissions = new[] { HelpdeskPermissions.Agents.Get },
        Context = HttpProjectionContextRequirement.Tenant)]
    Task<IdentityUserDto?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Get,
        Route = "deactivate",
        Kind = HttpProjectionOperationKind.Command,
        Permissions = new[] { HelpdeskPermissions.Agents.Update, PlatformHttpPermissions.Users.Manage },
        Context = HttpProjectionContextRequirement.Tenant)]
    Task<IdentityUserDto> DeactivateAsync(Guid id, CancellationToken cancellationToken = default);
}
