using CrestCreates.Authorization.Abstractions;
using CrestCreates.Data.Abstractions;
using CrestCreates.Domain.Shared.Attributes;
using CrestCreates.Domain.Shared.Exceptions;
using CrestCreates.MultiTenancy.Abstract;
using EnterpriseManagement.Application.Contracts.DTOs;
using EnterpriseManagement.Application.Contracts.Integration;
using EnterpriseManagement.Application.Contracts.Interfaces;
using EnterpriseManagement.Application.Events;
using EnterpriseManagement.Domain.Entities;
using EnterpriseManagement.Domain.Shared.Enums;
using EnterpriseManagement.Domain.Shared.Permissions;

namespace EnterpriseManagement.Application.Services;

/// <summary>
/// P2.1 MES 工单执行面：创建工单、开工、报工、完工——生产订单执行闭环的服务边界。
/// 每个操作在显式 <see cref="OrmProvider.PalORM"/> 帧内运行。
/// </summary>
[CrestService]
[CapabilityCompatibilityProjection(
    ContractType = typeof(IMesWorkOrderAppService),
    RegistrationMode = HttpProjectionRegistrationMode.ExplicitHost,
    RoutePrefix = "api/mes-work-orders",
    CapabilityIdPrefix = "compat.appservice.mes-work-orders")]
public class MesWorkOrderAppService : IMesWorkOrderAppService
{
    private readonly IMesWorkOrderRepository _workOrders;
    private readonly IMesProductionOrderRepository _productionOrders;
    private readonly IMesOperationReportRepository _reports;
    private readonly IUnitOfWorkManager _unitOfWorkManager;
    private readonly IPermissionChecker _permissionChecker;
    private readonly ICurrentTenant _currentTenant;
    private readonly ICurrentUser _currentUser;
    private readonly ErpIntegrationOutbox _outbox;

    public MesWorkOrderAppService(
        IMesWorkOrderRepository workOrders,
        IMesProductionOrderRepository productionOrders,
        IMesOperationReportRepository reports,
        IUnitOfWorkManager unitOfWorkManager,
        IPermissionChecker permissionChecker,
        ICurrentTenant currentTenant,
        ICurrentUser currentUser,
        ErpIntegrationOutbox outbox)
    {
        _workOrders = workOrders;
        _productionOrders = productionOrders;
        _reports = reports;
        _unitOfWorkManager = unitOfWorkManager;
        _permissionChecker = permissionChecker;
        _currentTenant = currentTenant;
        _currentUser = currentUser;
        _outbox = outbox;
    }

    public async Task<MesWorkOrderDto> CreateAsync(
        CreateMesWorkOrderRequest input, CancellationToken cancellationToken = default)
    {
        await _permissionChecker.CheckAsync(MesPermissions.WorkOrders.Create);
        var tenantId = _currentTenant.Id
            ?? throw new InvalidOperationException("A tenant context is required to create MES work orders.");
        var workOrder = await InPalOrmAsync(
            async ct =>
            {
                var order = await _productionOrders.GetAsync(input.ProductionOrderId, ct)
                    ?? throw new CrestEntityNotFoundException(nameof(MesProductionOrder), input.ProductionOrderId);
                if (order.Status is not (MesProductionOrderStatus.Released or MesProductionOrderStatus.InProduction))
                    throw new InvalidOperationException(
                        $"Production order '{order.OrderNumber}' is '{order.Status}'; work orders require Released or InProduction.");
                var existing = await _workOrders.GetListAsync(order.Id, ct);
                if (existing.Any(candidate =>
                        string.Equals(candidate.OperationCode, input.OperationCode, StringComparison.Ordinal)))
                    throw new ArgumentException(
                        $"Operation '{input.OperationCode}' already exists on production order '{order.OrderNumber}'.",
                        nameof(input));

                var created = new MesWorkOrder(
                    Guid.NewGuid(),
                    tenantId,
                    order.Id,
                    input.OperationCode,
                    input.OperationName,
                    input.PlannedQuantity,
                    _currentUser.OrganizationId,
                    _currentUser.Id);
                await _workOrders.InsertAsync(created, ct);
                return created;
            },
            cancellationToken);
        return MapToDto(workOrder);
    }

    public async Task<IReadOnlyList<MesWorkOrderDto>> GetListAsync(
        Guid productionOrderId, CancellationToken cancellationToken = default)
    {
        await _permissionChecker.CheckAsync(MesPermissions.WorkOrders.Search);
        var workOrders = await InPalOrmAsync(
            ct => _workOrders.GetListAsync(productionOrderId, ct),
            cancellationToken);
        return workOrders
            .OrderBy(workOrder => workOrder.OperationCode, StringComparer.Ordinal)
            .Select(MapToDto)
            .ToList();
    }

    public async Task<MesWorkOrderDto?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await _permissionChecker.CheckAsync(MesPermissions.WorkOrders.Get);
        var workOrder = await InPalOrmAsync(ct => _workOrders.GetAsync(id, ct), cancellationToken);
        return workOrder is null ? throw new CrestEntityNotFoundException(nameof(MesWorkOrder), id) : MapToDto(workOrder);
    }

    public async Task<MesWorkOrderDto> StartAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await _permissionChecker.CheckAsync(MesPermissions.WorkOrders.Start);
        var workOrder = await TransitionAsync(id, (workOrder, _) =>
        {
            workOrder.Start(_currentUser.Id);
            return Task.CompletedTask;
        }, cancellationToken);
        return MapToDto(workOrder);
    }

    public async Task<MesWorkOrderDto> ReportAsync(
        Guid id, ReportMesWorkRequest input, CancellationToken cancellationToken = default)
    {
        await _permissionChecker.CheckAsync(MesPermissions.WorkOrders.Report);
        var workOrder = await InPalOrmAsync(
            async ct =>
            {
                var loaded = await _workOrders.GetAsync(id, ct)
                    ?? throw new CrestEntityNotFoundException(nameof(MesWorkOrder), id);
                loaded.Report(input.Quantity, input.QualifiedQuantity, _currentUser.Id);
                var report = new MesOperationReport(
                    Guid.NewGuid(),
                    loaded.TenantId,
                    loaded.Id,
                    loaded.ProductionOrderId,
                    input.Quantity,
                    input.QualifiedQuantity,
                    input.Note,
                    Guid.TryParse(_currentUser.Id, out var reportedBy) ? reportedBy : Guid.Empty,
                    _currentUser.OrganizationId,
                    _currentUser.Id);
                await _reports.InsertAsync(report, ct);
                await _workOrders.UpdateAsync(loaded, ct);
                return loaded;
            },
            cancellationToken);
        return MapToDto(workOrder);
    }

    public async Task<IReadOnlyList<MesOperationReportDto>> GetReportsAsync(
        Guid id, CancellationToken cancellationToken = default)
    {
        await _permissionChecker.CheckAsync(MesPermissions.WorkOrders.Get);
        var reports = await InPalOrmAsync(ct => _reports.GetListAsync(id, ct), cancellationToken);
        return reports
            .OrderByDescending(report => report.ReportedAt)
            .Select(MapToDto)
            .ToList();
    }

    public async Task<MesWorkOrderDto> CompleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await _permissionChecker.CheckAsync(MesPermissions.WorkOrders.Complete);
        var workOrder = await InPalOrmAsync(
            async ct =>
            {
                var loaded = await _workOrders.GetAsync(id, ct)
                    ?? throw new CrestEntityNotFoundException(nameof(MesWorkOrder), id);
                loaded.Complete(_currentUser.Id);
                await _workOrders.UpdateAsync(loaded, ct);
                // P2.4：集成事件与工单完工在同一 PalORM 帧（原生事务）内原子追加。
                await _outbox.AppendAsync(
                    new MesWorkOrderCompleted(
                        loaded.Id,
                        loaded.CompletedQuantity,
                        new DateTimeOffset(loaded.CompletedAt ?? DateTime.UtcNow, TimeSpan.Zero),
                        Guid.TryParse(loaded.TenantId, out var tenantId) ? tenantId : Guid.Empty),
                    ct);
                return loaded;
            },
            cancellationToken);
        return MapToDto(workOrder);
    }

    private Task<MesWorkOrder> TransitionAsync(
        Guid id,
        Func<MesWorkOrder, CancellationToken, Task> transition,
        CancellationToken cancellationToken)
        => InPalOrmAsync(
            async ct =>
            {
                var loaded = await _workOrders.GetAsync(id, ct)
                    ?? throw new CrestEntityNotFoundException(nameof(MesWorkOrder), id);
                await transition(loaded, ct);
                await _workOrders.UpdateAsync(loaded, ct);
                return loaded;
            },
            cancellationToken);

    private Task<T> InPalOrmAsync<T>(
        Func<CancellationToken, Task<T>> action, CancellationToken cancellationToken)
        => _unitOfWorkManager.ExecuteAsync(
            action,
            new UnitOfWorkOptions { Provider = OrmProvider.PalORM },
            cancellationToken);

    private static MesWorkOrderDto MapToDto(MesWorkOrder workOrder) => new()
    {
        Id = workOrder.Id,
        TenantId = workOrder.TenantId,
        ProductionOrderId = workOrder.ProductionOrderId,
        OperationCode = workOrder.OperationCode,
        OperationName = workOrder.OperationName,
        PlannedQuantity = workOrder.PlannedQuantity,
        CompletedQuantity = workOrder.CompletedQuantity,
        QualifiedQuantity = workOrder.QualifiedQuantity,
        Status = workOrder.Status,
        StartedAt = workOrder.StartedAt,
        CompletedAt = workOrder.CompletedAt,
        OrganizationId = workOrder.OrganizationId,
        CreationTime = workOrder.CreationTime,
        CreatorId = workOrder.CreatorId,
        LastModificationTime = workOrder.LastModificationTime,
        LastModifierId = workOrder.LastModifierId,
        ConcurrencyStamp = workOrder.ConcurrencyStamp
    };

    private static MesOperationReportDto MapToDto(MesOperationReport report) => new()
    {
        Id = report.Id,
        TenantId = report.TenantId,
        WorkOrderId = report.WorkOrderId,
        ProductionOrderId = report.ProductionOrderId,
        Quantity = report.Quantity,
        QualifiedQuantity = report.QualifiedQuantity,
        Note = report.Note,
        ReportedByUserId = report.ReportedByUserId,
        ReportedAt = report.ReportedAt,
        OrganizationId = report.OrganizationId,
        CreationTime = report.CreationTime,
        CreatorId = report.CreatorId,
        ConcurrencyStamp = report.ConcurrencyStamp
    };
}
