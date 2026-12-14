using CrestCreates.Domain.Shared.Attributes;
using EnterpriseManagement.Application.Contracts.DTOs;
using EnterpriseManagement.Domain.Shared.Permissions;

namespace EnterpriseManagement.Application.Contracts.Interfaces;

public interface ISalesShipmentAppService
{
    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Post,
        Route = "",
        Kind = HttpProjectionOperationKind.Command,
        Body = HttpProjectionBodyPolicy.Required,
        Permissions = new[] { ErpPermissions.SalesShipments.Create })]
    Task<SalesShipmentDto> CreateAsync(CreateSalesShipmentDto input, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Get,
        Route = "{id}",
        Kind = HttpProjectionOperationKind.Query,
        Permissions = new[] { ErpPermissions.SalesShipments.Get })]
    Task<SalesShipmentDto?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Get,
        Route = "all",
        Kind = HttpProjectionOperationKind.Query,
        Permissions = new[] { ErpPermissions.SalesShipments.Search })]
    Task<IReadOnlyList<SalesShipmentDto>> GetAllAsync(CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Put,
        Route = "{id}",
        Kind = HttpProjectionOperationKind.Command,
        Body = HttpProjectionBodyPolicy.Required,
        Permissions = new[] { ErpPermissions.SalesShipments.Update })]
    Task<SalesShipmentDto> UpdateAsync(Guid id, UpdateSalesShipmentDto input, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Delete,
        Route = "{id}",
        Kind = HttpProjectionOperationKind.Command,
        Permissions = new[] { ErpPermissions.SalesShipments.Delete },
        RequiresConcurrencyToken = true)]
    Task DeleteAsync(Guid id, string? expectedStamp = null, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Post,
        Route = "{id}/post",
        Kind = HttpProjectionOperationKind.Command,
        Permissions = new[] { ErpPermissions.SalesShipments.Post })]
    Task<SalesShipmentDto> PostAsync(Guid id, CancellationToken cancellationToken = default);
}
