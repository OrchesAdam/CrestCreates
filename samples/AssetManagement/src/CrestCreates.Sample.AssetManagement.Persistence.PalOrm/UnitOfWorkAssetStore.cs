using CrestCreates.Data.Abstractions;
using CrestCreates.Sample.AssetManagement.Application;
using CrestCreates.Sample.AssetManagement.Domain.Entities;

namespace CrestCreates.Sample.AssetManagement.Persistence.PalOrm;

/// <summary>
/// P5 D7 轨 2：把 <see cref="PalOrmAssetStore"/> 的每次调用放进工作单元窗口
/// （已有环境窗口时加入，否则新建），使既有领域写路径在 palorm 模式下透明持久化
/// （PORM-I02 需要活动会话帧；in-memory 路径无此要求）。
/// </summary>
public sealed class UnitOfWorkAssetStore(IUnitOfWorkManager unitOfWorkManager, PalOrmAssetStore inner) : IAssetStore
{
    public Task InitializeAsync(CancellationToken cancellationToken = default)
        => unitOfWorkManager.ExecuteAsync(
            async ct => { await inner.InitializeAsync(ct).ConfigureAwait(false); return true; },
            cancellationToken: cancellationToken);

    public Task AddAsync(Asset asset, CancellationToken cancellationToken = default)
        => unitOfWorkManager.ExecuteAsync(
            async ct => { await inner.AddAsync(asset, ct).ConfigureAwait(false); return true; },
            cancellationToken: cancellationToken);

    public Task<Asset?> GetAsync(string tenantId, Guid assetId, CancellationToken cancellationToken = default)
        => unitOfWorkManager.ExecuteAsync(
            ct => inner.GetAsync(tenantId, assetId, ct),
            cancellationToken: cancellationToken);

    public Task<IReadOnlyList<Asset>> ListAsync(string tenantId, CancellationToken cancellationToken = default)
        => unitOfWorkManager.ExecuteAsync(
            ct => inner.ListAsync(tenantId, ct),
            cancellationToken: cancellationToken);

    public Task UpdateAsync(Asset asset, string expectedConcurrencyStamp, CancellationToken cancellationToken = default)
        => unitOfWorkManager.ExecuteAsync(
            async ct => { await inner.UpdateAsync(asset, expectedConcurrencyStamp, ct).ConfigureAwait(false); return true; },
            cancellationToken: cancellationToken);

    public Task SaveAssignmentAsync(
        Asset asset, string expectedConcurrencyStamp, AssetAssignment assignment, CancellationToken cancellationToken = default)
        => unitOfWorkManager.ExecuteAsync(
            async ct => { await inner.SaveAssignmentAsync(asset, expectedConcurrencyStamp, assignment, ct).ConfigureAwait(false); return true; },
            cancellationToken: cancellationToken);

    public Task SaveReturnAsync(
        Asset asset, string expectedConcurrencyStamp, Guid assignmentId, CancellationToken cancellationToken = default)
        => unitOfWorkManager.ExecuteAsync(
            async ct => { await inner.SaveReturnAsync(asset, expectedConcurrencyStamp, assignmentId, ct).ConfigureAwait(false); return true; },
            cancellationToken: cancellationToken);

    public Task SaveMaintenanceDecisionAsync(
        Asset asset, string expectedConcurrencyStamp, MaintenanceRecord record, CancellationToken cancellationToken = default)
        => unitOfWorkManager.ExecuteAsync(
            async ct => { await inner.SaveMaintenanceDecisionAsync(asset, expectedConcurrencyStamp, record, ct).ConfigureAwait(false); return true; },
            cancellationToken: cancellationToken);
}
