using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Domain.Shared.Attributes;
using SaaSHelpdesk.Application.Contracts.DTOs;
using SaaSHelpdesk.Domain.Shared.Permissions;

namespace SaaSHelpdesk.Application.Contracts.Interfaces;

public interface ITicketAppService
{
    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Post,
        Route = "",
        Kind = HttpProjectionOperationKind.Command,
        Body = HttpProjectionBodyPolicy.Required,
        Permissions = new[] { HelpdeskPermissions.Tickets.Create },
        RequiresValidator = true,
        Context = HttpProjectionContextRequirement.Tenant)]
    Task<TicketDto> CreateAsync(CreateTicketDto input, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Get,
        Route = "{id}",
        Kind = HttpProjectionOperationKind.Query,
        Permissions = new[] { HelpdeskPermissions.Tickets.Get },
        Context = HttpProjectionContextRequirement.Tenant)]
    Task<TicketDto?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Get,
        Route = "all",
        Kind = HttpProjectionOperationKind.Query,
        Permissions = new[] { HelpdeskPermissions.Tickets.Search },
        Context = HttpProjectionContextRequirement.Tenant)]
    Task<IReadOnlyList<TicketDto>> GetAllAsync(CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Put,
        Route = "{id}",
        Kind = HttpProjectionOperationKind.Command,
        Body = HttpProjectionBodyPolicy.Required,
        Permissions = new[] { HelpdeskPermissions.Tickets.Update },
        RequiresValidator = true,
        Context = HttpProjectionContextRequirement.Tenant)]
    Task<TicketDto> UpdateAsync(Guid id, UpdateTicketDto input, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Delete,
        Route = "{id}",
        Kind = HttpProjectionOperationKind.Command,
        Permissions = new[] { HelpdeskPermissions.Tickets.Delete },
        RequiresConcurrencyToken = true,
        Context = HttpProjectionContextRequirement.Tenant)]
    Task DeleteAsync(Guid id, string? expectedStamp = null, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Get,
        Route = "assign",
        Kind = HttpProjectionOperationKind.Command,
        Permissions = new[] { HelpdeskPermissions.Tickets.Update },
        Context = HttpProjectionContextRequirement.Tenant)]
    Task<TicketDto> AssignAsync(Guid id, Guid agentId, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Get,
        Route = "resolve",
        Kind = HttpProjectionOperationKind.Command,
        Permissions = new[] { HelpdeskPermissions.Tickets.Update },
        Context = HttpProjectionContextRequirement.Tenant)]
    Task<TicketDto> ResolveAsync(Guid id, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Get,
        Route = "close",
        Kind = HttpProjectionOperationKind.Command,
        Permissions = new[] { HelpdeskPermissions.Tickets.Update },
        Context = HttpProjectionContextRequirement.Tenant)]
    Task<TicketDto> CloseAsync(Guid id, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Get,
        Route = "by-customer/{customerId}",
        Kind = HttpProjectionOperationKind.Query,
        Permissions = new[] { HelpdeskPermissions.Tickets.Get },
        Context = HttpProjectionContextRequirement.Tenant)]
    Task<List<TicketDto>> GetByCustomerAsync(Guid customerId, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Get,
        Route = "by-assignee/{assigneeId}",
        Kind = HttpProjectionOperationKind.Query,
        Permissions = new[] { HelpdeskPermissions.Tickets.Get },
        Context = HttpProjectionContextRequirement.Tenant)]
    Task<List<TicketDto>> GetByAssigneeAsync(Guid assigneeId, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Get,
        Route = "overdue",
        Kind = HttpProjectionOperationKind.Query,
        Permissions = new[] { HelpdeskPermissions.Tickets.Search },
        Context = HttpProjectionContextRequirement.Tenant)]
    Task<List<TicketDto>> GetOverdueAsync(CancellationToken cancellationToken = default);
}
