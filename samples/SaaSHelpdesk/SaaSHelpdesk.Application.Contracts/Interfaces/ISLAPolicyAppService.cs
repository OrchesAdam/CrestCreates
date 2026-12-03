using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Domain.Shared.Attributes;
using SaaSHelpdesk.Application.Contracts.DTOs;
using SaaSHelpdesk.Domain.Shared.Permissions;

namespace SaaSHelpdesk.Application.Contracts.Interfaces;

public interface ISLAPolicyAppService
{
    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Post,
        Route = "",
        Kind = HttpProjectionOperationKind.Command,
        Body = HttpProjectionBodyPolicy.Required,
        Permissions = new[] { HelpdeskPermissions.SLAPolicies.Create },
        RequiresValidator = true,
        Context = HttpProjectionContextRequirement.Tenant)]
    Task<SLAPolicyDto> CreateAsync(CreateSLAPolicyDto input, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Get,
        Route = "{id}",
        Kind = HttpProjectionOperationKind.Query,
        Permissions = new[] { HelpdeskPermissions.SLAPolicies.Get },
        Context = HttpProjectionContextRequirement.Tenant)]
    Task<SLAPolicyDto?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Get,
        Route = "all",
        Kind = HttpProjectionOperationKind.Query,
        Permissions = new[] { HelpdeskPermissions.SLAPolicies.Search },
        Context = HttpProjectionContextRequirement.Tenant)]
    Task<IReadOnlyList<SLAPolicyDto>> GetAllAsync(CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Put,
        Route = "{id}",
        Kind = HttpProjectionOperationKind.Command,
        Body = HttpProjectionBodyPolicy.Required,
        Permissions = new[] { HelpdeskPermissions.SLAPolicies.Update },
        Context = HttpProjectionContextRequirement.Tenant)]
    Task<SLAPolicyDto> UpdateAsync(Guid id, UpdateSLAPolicyDto input, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Delete,
        Route = "{id}",
        Kind = HttpProjectionOperationKind.Command,
        Permissions = new[] { HelpdeskPermissions.SLAPolicies.Delete },
        RequiresConcurrencyToken = true,
        Context = HttpProjectionContextRequirement.Tenant)]
    Task DeleteAsync(Guid id, string? expectedStamp = null, CancellationToken cancellationToken = default);
}
