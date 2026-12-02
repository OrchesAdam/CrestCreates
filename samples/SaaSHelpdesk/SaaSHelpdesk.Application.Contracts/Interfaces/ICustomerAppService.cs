using System;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Domain.Shared.Attributes;
using SaaSHelpdesk.Application.Contracts.DTOs;
using SaaSHelpdesk.Domain.Shared.Permissions;

namespace SaaSHelpdesk.Application.Contracts.Interfaces;

public interface ICustomerAppService
{
    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Post,
        Route = "",
        Kind = HttpProjectionOperationKind.Command,
        Body = HttpProjectionBodyPolicy.Required,
        Permissions = new[] { HelpdeskPermissions.Customers.Create },
        RequiresValidator = true,
        Context = HttpProjectionContextRequirement.Tenant)]
    Task<CustomerDto> CreateAsync(CreateCustomerDto input, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Get,
        Route = "{id}",
        Kind = HttpProjectionOperationKind.Query,
        Permissions = new[] { HelpdeskPermissions.Customers.Get },
        Context = HttpProjectionContextRequirement.Tenant)]
    Task<CustomerDto?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Get,
        Route = "all",
        Kind = HttpProjectionOperationKind.Query,
        Permissions = new[] { HelpdeskPermissions.Customers.Search },
        Context = HttpProjectionContextRequirement.Tenant)]
    Task<IReadOnlyList<CustomerDto>> GetAllAsync(CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Put,
        Route = "{id}",
        Kind = HttpProjectionOperationKind.Command,
        Body = HttpProjectionBodyPolicy.Required,
        Permissions = new[] { HelpdeskPermissions.Customers.Update },
        RequiresValidator = true,
        Context = HttpProjectionContextRequirement.Tenant)]
    Task<CustomerDto> UpdateAsync(Guid id, UpdateCustomerDto input, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Delete,
        Route = "{id}",
        Kind = HttpProjectionOperationKind.Command,
        Permissions = new[] { HelpdeskPermissions.Customers.Delete },
        RequiresConcurrencyToken = true,
        Context = HttpProjectionContextRequirement.Tenant)]
    Task DeleteAsync(Guid id, string? expectedStamp = null, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Get,
        Route = "activate",
        Kind = HttpProjectionOperationKind.Command,
        Permissions = new[] { HelpdeskPermissions.Customers.Update },
        Context = HttpProjectionContextRequirement.Tenant)]
    Task<CustomerDto> ActivateAsync(Guid id, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Get,
        Route = "deactivate",
        Kind = HttpProjectionOperationKind.Command,
        Permissions = new[] { HelpdeskPermissions.Customers.Update },
        Context = HttpProjectionContextRequirement.Tenant)]
    Task<CustomerDto> DeactivateAsync(Guid id, CancellationToken cancellationToken = default);
}
