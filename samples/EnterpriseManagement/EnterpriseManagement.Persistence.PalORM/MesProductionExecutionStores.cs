using CrestCreates.Authorization.Abstractions;
using CrestCreates.Data.PalORM.Repositories;
using CrestCreates.Data.PalORM.UnitOfWork;
using CrestCreates.Domain.DataFilter;
using CrestCreates.MultiTenancy.Abstract;
using EnterpriseManagement.Application.Contracts.Interfaces;
using EnterpriseManagement.Domain.Entities;
using PalORM.PostgreSql;

namespace EnterpriseManagement.Persistence.PalORM;

/// <summary>MES 工单 PalORM 适配：调用方持有活动 PalORM 工作单元帧。</summary>
public sealed class MesWorkOrderStore : IMesWorkOrderRepository
{
    private readonly PalOrmRepository<MesWorkOrder, Guid, PostgreSqlProvider> _repository;

    public MesWorkOrderStore(
        PalOrmUnitOfWork<PostgreSqlProvider> unitOfWork,
        ICurrentTenant currentTenant,
        ICurrentUser currentUser,
        DataFilterState dataFilterState)
    {
        _repository = new PalOrmRepository<MesWorkOrder, Guid, PostgreSqlProvider>(
            unitOfWork,
            currentTenant,
            currentUser,
            currentUserProvider: null,
            dataFilterState);
    }

    public Task<List<MesWorkOrder>> GetListAsync(Guid productionOrderId, CancellationToken cancellationToken = default)
        => _repository.GetListAsync(order => order.ProductionOrderId == productionOrderId, cancellationToken);

    public Task<MesWorkOrder?> GetAsync(Guid id, CancellationToken cancellationToken = default)
        => _repository.GetAsync(id, cancellationToken);

    public async Task InsertAsync(MesWorkOrder workOrder, CancellationToken cancellationToken = default)
        => await _repository.InsertAsync(workOrder, cancellationToken).ConfigureAwait(false);

    public async Task UpdateAsync(MesWorkOrder workOrder, CancellationToken cancellationToken = default)
        => await _repository.UpdateAsync(workOrder, cancellationToken).ConfigureAwait(false);
}

/// <summary>MES 报工流水 PalORM 适配（插入型）。</summary>
public sealed class MesOperationReportStore : IMesOperationReportRepository
{
    private readonly PalOrmRepository<MesOperationReport, Guid, PostgreSqlProvider> _repository;

    public MesOperationReportStore(
        PalOrmUnitOfWork<PostgreSqlProvider> unitOfWork,
        ICurrentTenant currentTenant,
        ICurrentUser currentUser,
        DataFilterState dataFilterState)
    {
        _repository = new PalOrmRepository<MesOperationReport, Guid, PostgreSqlProvider>(
            unitOfWork,
            currentTenant,
            currentUser,
            currentUserProvider: null,
            dataFilterState);
    }

    public Task<List<MesOperationReport>> GetListAsync(Guid workOrderId, CancellationToken cancellationToken = default)
        => _repository.GetListAsync(report => report.WorkOrderId == workOrderId, cancellationToken);

    public async Task InsertAsync(MesOperationReport report, CancellationToken cancellationToken = default)
        => await _repository.InsertAsync(report, cancellationToken).ConfigureAwait(false);
}
