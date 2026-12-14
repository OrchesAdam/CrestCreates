using CrestCreates.Domain.Shared.Attributes;
using EnterpriseManagement.Application.Contracts.DTOs;
using EnterpriseManagement.Domain.Shared.Permissions;

namespace EnterpriseManagement.Application.Contracts.Interfaces;

/// <summary>MES 工单执行面：工单创建、开工、报工与完工（生产订单执行闭环）。</summary>
public interface IMesWorkOrderAppService
{
    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Post,
        Route = "",
        Kind = HttpProjectionOperationKind.Command,
        Body = HttpProjectionBodyPolicy.Required,
        Permissions = new[] { MesPermissions.WorkOrders.Create })]
    Task<MesWorkOrderDto> CreateAsync(CreateMesWorkOrderRequest input, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Get,
        Route = "",
        Kind = HttpProjectionOperationKind.Query,
        Permissions = new[] { MesPermissions.WorkOrders.Search })]
    Task<IReadOnlyList<MesWorkOrderDto>> GetListAsync(Guid productionOrderId, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Get,
        Route = "{id}",
        Kind = HttpProjectionOperationKind.Query,
        Permissions = new[] { MesPermissions.WorkOrders.Get })]
    Task<MesWorkOrderDto?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Post,
        Route = "{id}/start",
        Kind = HttpProjectionOperationKind.Command,
        Permissions = new[] { MesPermissions.WorkOrders.Start })]
    Task<MesWorkOrderDto> StartAsync(Guid id, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Post,
        Route = "{id}/reports",
        Kind = HttpProjectionOperationKind.Command,
        Body = HttpProjectionBodyPolicy.Required,
        Permissions = new[] { MesPermissions.WorkOrders.Report })]
    Task<MesWorkOrderDto> ReportAsync(Guid id, ReportMesWorkRequest input, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Get,
        Route = "{id}/reports",
        Kind = HttpProjectionOperationKind.Query,
        Permissions = new[] { MesPermissions.WorkOrders.Get })]
    Task<IReadOnlyList<MesOperationReportDto>> GetReportsAsync(Guid id, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Post,
        Route = "{id}/complete",
        Kind = HttpProjectionOperationKind.Command,
        Permissions = new[] { MesPermissions.WorkOrders.Complete })]
    Task<MesWorkOrderDto> CompleteAsync(Guid id, CancellationToken cancellationToken = default);
}
