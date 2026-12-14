using CrestCreates.Domain.Shared.Attributes;
using EnterpriseManagement.Application.Contracts.DTOs;
using EnterpriseManagement.Domain.Shared.Permissions;

namespace EnterpriseManagement.Application.Contracts.Interfaces;

public interface IMesProductionOrderAppService
{
    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Post,
        Route = "",
        Kind = HttpProjectionOperationKind.Command,
        Body = HttpProjectionBodyPolicy.Required,
        Permissions = new[] { MesPermissions.ProductionOrders.Create })]
    Task<MesProductionOrderDto> CreateAsync(CreateMesProductionOrderDto input, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Get,
        Route = "{id}",
        Kind = HttpProjectionOperationKind.Query,
        Permissions = new[] { MesPermissions.ProductionOrders.Get })]
    Task<MesProductionOrderDto?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Get,
        Route = "all",
        Kind = HttpProjectionOperationKind.Query,
        Permissions = new[] { MesPermissions.ProductionOrders.Search })]
    Task<IReadOnlyList<MesProductionOrderDto>> GetAllAsync(CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Put,
        Route = "{id}",
        Kind = HttpProjectionOperationKind.Command,
        Body = HttpProjectionBodyPolicy.Required,
        Permissions = new[] { MesPermissions.ProductionOrders.Update })]
    Task<MesProductionOrderDto> UpdateAsync(Guid id, UpdateMesProductionOrderDto input, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Delete,
        Route = "{id}",
        Kind = HttpProjectionOperationKind.Command,
        Permissions = new[] { MesPermissions.ProductionOrders.Delete },
        RequiresConcurrencyToken = true)]
    Task DeleteAsync(Guid id, string? expectedStamp = null, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Post,
        Route = "{id}/release",
        Kind = HttpProjectionOperationKind.Command,
        Permissions = new[] { MesPermissions.ProductionOrders.Release })]
    Task<MesProductionOrderDto> ReleaseAsync(Guid id, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Post,
        Route = "{id}/start",
        Kind = HttpProjectionOperationKind.Command,
        Permissions = new[] { MesPermissions.ProductionOrders.Start })]
    Task<MesProductionOrderDto> StartAsync(Guid id, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Post,
        Route = "{id}/complete",
        Kind = HttpProjectionOperationKind.Command,
        Permissions = new[] { MesPermissions.ProductionOrders.Complete })]
    Task<MesProductionOrderDto> CompleteAsync(Guid id, CancellationToken cancellationToken = default);
}
