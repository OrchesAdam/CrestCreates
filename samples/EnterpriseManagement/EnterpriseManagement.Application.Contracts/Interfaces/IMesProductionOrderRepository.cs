using EnterpriseManagement.Domain.Entities;

namespace EnterpriseManagement.Application.Contracts.Interfaces;

/// <summary>
/// MES 生产订单有界仓储契约（PalORM 路线，P1.6 脚手架）。
/// 实现必须运行在 PalOrmUnitOfWork 活动事务内；不暴露 IQueryable。
/// </summary>
public interface IMesProductionOrderRepository
{
    Task<List<MesProductionOrder>> GetListAsync(CancellationToken cancellationToken = default);

    Task<MesProductionOrder?> GetAsync(Guid id, CancellationToken cancellationToken = default);

    Task InsertAsync(MesProductionOrder order, CancellationToken cancellationToken = default);

    Task UpdateAsync(MesProductionOrder order, CancellationToken cancellationToken = default);

    Task DeleteAsync(MesProductionOrder order, CancellationToken cancellationToken = default);
}
