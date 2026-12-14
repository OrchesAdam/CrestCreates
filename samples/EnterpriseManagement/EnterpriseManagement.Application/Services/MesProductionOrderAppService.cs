using CrestCreates.Authorization.Abstractions;
using CrestCreates.Data.Abstractions;
using CrestCreates.Domain.Shared.Attributes;
using CrestCreates.Domain.Shared.Exceptions;
using CrestCreates.MultiTenancy.Abstract;
using EnterpriseManagement.Application.Contracts.DTOs;
using EnterpriseManagement.Application.Contracts.Interfaces;
using EnterpriseManagement.Domain.Entities;
using EnterpriseManagement.Domain.Shared.Permissions;

namespace EnterpriseManagement.Application.Services;

/// <summary>
/// P1.6 MES 生产订单应用服务：显式 PalORM 工作单元帧（新模块默认路线）。
/// 每个操作在 <see cref="OrmProvider.PalORM"/> 帧内运行；EF 仍为宿主默认 Provider，二者不共享事务。
/// </summary>
[CrestService]
[CapabilityCompatibilityProjection(
    ContractType = typeof(IMesProductionOrderAppService),
    RegistrationMode = HttpProjectionRegistrationMode.ExplicitHost,
    RoutePrefix = "api/mes-production-orders",
    CapabilityIdPrefix = "compat.appservice.mes-production-orders")]
public class MesProductionOrderAppService : IMesProductionOrderAppService
{
    private readonly IMesProductionOrderRepository _repository;
    private readonly IMesWorkOrderRepository _workOrders;
    private readonly IUnitOfWorkManager _unitOfWorkManager;
    private readonly IPermissionChecker _permissionChecker;
    private readonly ICurrentTenant _currentTenant;
    private readonly ICurrentUser _currentUser;

    public MesProductionOrderAppService(
        IMesProductionOrderRepository repository,
        IMesWorkOrderRepository workOrders,
        IUnitOfWorkManager unitOfWorkManager,
        IPermissionChecker permissionChecker,
        ICurrentTenant currentTenant,
        ICurrentUser currentUser)
    {
        _repository = repository;
        _workOrders = workOrders;
        _unitOfWorkManager = unitOfWorkManager;
        _permissionChecker = permissionChecker;
        _currentTenant = currentTenant;
        _currentUser = currentUser;
    }

    public async Task<MesProductionOrderDto> CreateAsync(
        CreateMesProductionOrderDto input, CancellationToken cancellationToken = default)
    {
        await _permissionChecker.CheckAsync(MesPermissions.ProductionOrders.Create);
        var tenantId = _currentTenant.Id
            ?? throw new InvalidOperationException("A tenant context is required to create MES production orders.");
        var order = new MesProductionOrder(
            Guid.NewGuid(),
            tenantId,
            input.OrderNumber,
            input.MaterialCode,
            input.Quantity,
            input.PlannedStartDate,
            _currentUser.OrganizationId,
            _currentUser.Id);
        await InPalOrmAsync(
            async ct =>
            {
                await _repository.InsertAsync(order, ct);
                return true;
            },
            cancellationToken);
        return MapToDto(order);
    }

    public async Task<MesProductionOrderDto?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await _permissionChecker.CheckAsync(MesPermissions.ProductionOrders.Get);
        var order = await InPalOrmAsync(ct => _repository.GetAsync(id, ct), cancellationToken);
        return order is null ? throw new CrestEntityNotFoundException(nameof(MesProductionOrder), id) : MapToDto(order);
    }

    public async Task<IReadOnlyList<MesProductionOrderDto>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        await _permissionChecker.CheckAsync(MesPermissions.ProductionOrders.Search);
        var orders = await InPalOrmAsync(ct => _repository.GetListAsync(ct), cancellationToken);
        return orders
            .OrderBy(order => order.OrderNumber, StringComparer.Ordinal)
            .Select(MapToDto)
            .ToList();
    }

    public async Task<MesProductionOrderDto> UpdateAsync(
        Guid id, UpdateMesProductionOrderDto input, CancellationToken cancellationToken = default)
    {
        await _permissionChecker.CheckAsync(MesPermissions.ProductionOrders.Update);
        var order = await InPalOrmAsync(
            async ct =>
            {
                var loaded = await _repository.GetAsync(id, ct)
                    ?? throw new CrestEntityNotFoundException(nameof(MesProductionOrder), id);
                if (!string.IsNullOrEmpty(input.ConcurrencyStamp))
                    loaded.ConcurrencyStamp = input.ConcurrencyStamp;
                loaded.UpdatePlan(input.MaterialCode, input.Quantity, input.PlannedStartDate, _currentUser.Id);
                await _repository.UpdateAsync(loaded, ct);
                return loaded;
            },
            cancellationToken);
        return MapToDto(order);
    }

    public async Task DeleteAsync(
        Guid id, string? expectedStamp = null, CancellationToken cancellationToken = default)
    {
        await _permissionChecker.CheckAsync(MesPermissions.ProductionOrders.Delete);
        await InPalOrmAsync(
            async ct =>
            {
                var loaded = await _repository.GetAsync(id, ct)
                    ?? throw new CrestEntityNotFoundException(nameof(MesProductionOrder), id);
                if (!string.IsNullOrEmpty(expectedStamp))
                    loaded.ConcurrencyStamp = expectedStamp;
                await _repository.DeleteAsync(loaded, ct);
                return true;
            },
            cancellationToken);
    }

    public async Task<MesProductionOrderDto> ReleaseAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await _permissionChecker.CheckAsync(MesPermissions.ProductionOrders.Release);
        var order = await TransitionAsync(id, order => order.Release(_currentUser.Id), cancellationToken);
        return MapToDto(order);
    }

    public async Task<MesProductionOrderDto> StartAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await _permissionChecker.CheckAsync(MesPermissions.ProductionOrders.Start);
        var order = await TransitionAsync(id, order => order.Start(_currentUser.Id), cancellationToken);
        return MapToDto(order);
    }

    public async Task<MesProductionOrderDto> CompleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await _permissionChecker.CheckAsync(MesPermissions.ProductionOrders.Complete);
        var order = await TransitionAsync(
            id,
            async (loaded, ct) =>
            {
                var workOrders = await _workOrders.GetListAsync(loaded.Id, ct);
                if (workOrders.Count == 0)
                    throw new InvalidOperationException(
                        $"Production order '{loaded.OrderNumber}' has no work orders; complete is not allowed.");
                if (workOrders.Any(workOrder => workOrder.Status != EnterpriseManagement.Domain.Shared.Enums.MesWorkOrderStatus.Completed))
                    throw new InvalidOperationException(
                        $"Production order '{loaded.OrderNumber}' still has unfinished work orders.");
                loaded.Complete(_currentUser.Id);
            },
            cancellationToken);
        return MapToDto(order);
    }

    private Task<MesProductionOrder> TransitionAsync(
        Guid id,
        Action<MesProductionOrder> transition,
        CancellationToken cancellationToken)
        => TransitionAsync(id, (order, _) =>
        {
            transition(order);
            return Task.CompletedTask;
        }, cancellationToken);

    private Task<MesProductionOrder> TransitionAsync(
        Guid id,
        Func<MesProductionOrder, CancellationToken, Task> transition,
        CancellationToken cancellationToken)
        => InPalOrmAsync(
            async ct =>
            {
                var loaded = await _repository.GetAsync(id, ct)
                    ?? throw new CrestEntityNotFoundException(nameof(MesProductionOrder), id);
                await transition(loaded, ct);
                await _repository.UpdateAsync(loaded, ct);
                return loaded;
            },
            cancellationToken);

    private Task<T> InPalOrmAsync<T>(
        Func<CancellationToken, Task<T>> action, CancellationToken cancellationToken)
        => _unitOfWorkManager.ExecuteAsync(
            action,
            new UnitOfWorkOptions { Provider = OrmProvider.PalORM },
            cancellationToken);

    private static MesProductionOrderDto MapToDto(MesProductionOrder order) => new()
    {
        Id = order.Id,
        TenantId = order.TenantId,
        OrderNumber = order.OrderNumber,
        MaterialCode = order.MaterialCode,
        Quantity = order.Quantity,
        Status = order.Status,
        PlannedStartDate = order.PlannedStartDate,
        OrganizationId = order.OrganizationId,
        CreationTime = order.CreationTime,
        CreatorId = order.CreatorId,
        LastModificationTime = order.LastModificationTime,
        LastModifierId = order.LastModifierId,
        ConcurrencyStamp = order.ConcurrencyStamp
    };
}
