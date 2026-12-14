using EnterpriseManagement.Domain.Entities;

namespace EnterpriseManagement.Application.Contracts.Interfaces;

/// <summary>MES 工单有界仓储契约（PalORM）：调用方负责活动 PalORM 工作单元帧。</summary>
public interface IMesWorkOrderRepository
{
    Task<List<MesWorkOrder>> GetListAsync(Guid productionOrderId, CancellationToken cancellationToken = default);

    Task<MesWorkOrder?> GetAsync(Guid id, CancellationToken cancellationToken = default);

    Task InsertAsync(MesWorkOrder workOrder, CancellationToken cancellationToken = default);

    Task UpdateAsync(MesWorkOrder workOrder, CancellationToken cancellationToken = default);
}

/// <summary>MES 报工流水有界仓储契约（插入型聚合）。</summary>
public interface IMesOperationReportRepository
{
    Task<List<MesOperationReport>> GetListAsync(Guid workOrderId, CancellationToken cancellationToken = default);

    Task InsertAsync(MesOperationReport report, CancellationToken cancellationToken = default);
}
