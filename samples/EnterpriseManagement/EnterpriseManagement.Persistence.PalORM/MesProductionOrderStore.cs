using CrestCreates.Authorization.Abstractions;
using CrestCreates.Data.PalORM.Repositories;
using CrestCreates.Data.PalORM.UnitOfWork;
using CrestCreates.Domain.DataFilter;
using CrestCreates.MultiTenancy.Abstract;
using EnterpriseManagement.Application.Contracts.Interfaces;
using EnterpriseManagement.Domain.Entities;
using PalORM.PostgreSql;

namespace EnterpriseManagement.Persistence.PalORM;

/// <summary>
/// P1.6：MES 生产订单的 PalORM 薄适配——直映聚合，写路径只经领域行为 +
/// <see cref="PalOrmRepository{TEntity,TKey,TProvider}"/>；调用方负责活动
/// <c>PalOrmUnitOfWork</c> 帧（PORM-I02），本类型不做自治会话回退。
/// </summary>
public sealed class MesProductionOrderStore : IMesProductionOrderRepository
{
    private readonly PalOrmRepository<MesProductionOrder, Guid, PostgreSqlProvider> _repository;

    public MesProductionOrderStore(
        PalOrmUnitOfWork<PostgreSqlProvider> unitOfWork,
        ICurrentTenant currentTenant,
        ICurrentUser currentUser,
        DataFilterState dataFilterState)
    {
        _repository = new PalOrmRepository<MesProductionOrder, Guid, PostgreSqlProvider>(
            unitOfWork,
            currentTenant,
            currentUser,
            currentUserProvider: null,
            dataFilterState);
    }

    public Task<List<MesProductionOrder>> GetListAsync(CancellationToken cancellationToken = default)
        => _repository.GetListAsync(cancellationToken);

    public Task<MesProductionOrder?> GetAsync(Guid id, CancellationToken cancellationToken = default)
        => _repository.GetAsync(id, cancellationToken);

    public async Task InsertAsync(MesProductionOrder order, CancellationToken cancellationToken = default)
        => await _repository.InsertAsync(order, cancellationToken).ConfigureAwait(false);

    public async Task UpdateAsync(MesProductionOrder order, CancellationToken cancellationToken = default)
        => await _repository.UpdateAsync(order, cancellationToken).ConfigureAwait(false);

    public async Task DeleteAsync(MesProductionOrder order, CancellationToken cancellationToken = default)
        => await _repository.DeleteAsync(order, cancellationToken).ConfigureAwait(false);
}
