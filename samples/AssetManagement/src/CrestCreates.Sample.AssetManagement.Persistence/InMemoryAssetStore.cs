using System.Collections.Concurrent;
using CrestCreates.Sample.AssetManagement.Application;
using CrestCreates.Sample.AssetManagement.Domain.Entities;

namespace CrestCreates.Sample.AssetManagement.Persistence;

/// <summary>内存版存储：以快照模拟持久化边界（与 SQLite/PalORM 同语义），
/// 并发戳由存储独占轮换，旧戳经 expectedConcurrencyStamp 传入（R4-01 冻结）。</summary>
public sealed class InMemoryAssetStore : IAssetStore
{
    private readonly ConcurrentDictionary<(string Tenant, Guid Id), Asset> _assets = new();

    // R5-01: check-and-update must be atomic. ConcurrentDictionary only makes the
    // individual TryGetValue/assignment atomic, so two snapshots carrying the same
    // stamp could both pass the guard and last-writer-wins would silently drop one.
    private readonly object _writeGate = new();

    public Task InitializeAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task AddAsync(Asset asset, CancellationToken cancellationToken = default)
    {
        if (!_assets.TryAdd((asset.TenantId, asset.Id), Snapshot(asset)))
            throw new InvalidOperationException($"Asset '{asset.Id}' already exists.");
        return Task.CompletedTask;
    }

    public Task<Asset?> GetAsync(string tenantId, Guid assetId, CancellationToken cancellationToken = default)
        => Task.FromResult(_assets.TryGetValue((tenantId, assetId), out var current) ? Snapshot(current) : null);

    public Task<IReadOnlyList<Asset>> ListAsync(string tenantId, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<Asset>>(
            _assets.Where(pair => pair.Key.Tenant == tenantId).Select(pair => Snapshot(pair.Value)).ToArray());

    public Task UpdateAsync(Asset asset, string expectedConcurrencyStamp, CancellationToken cancellationToken = default)
    {
        lock (_writeGate)
        {
            // Snapshot CAS: the persisted stamp string decides the write, never entity identity.
            if (!_assets.TryGetValue((asset.TenantId, asset.Id), out var current)
                || current.ConcurrencyStamp != expectedConcurrencyStamp)
                throw new InvalidOperationException($"Asset '{asset.Id}' was changed.");
            asset.SetConcurrencyStamp(Guid.NewGuid().ToString("N"));
            _assets[(asset.TenantId, asset.Id)] = Snapshot(asset);
        }

        return Task.CompletedTask;
    }

    public Task SaveAssignmentAsync(Asset asset, string expectedConcurrencyStamp, AssetAssignment assignment, CancellationToken cancellationToken = default)
        => UpdateAsync(asset, expectedConcurrencyStamp, cancellationToken);

    public Task SaveReturnAsync(Asset asset, string expectedConcurrencyStamp, Guid assignmentId, CancellationToken cancellationToken = default)
        => UpdateAsync(asset, expectedConcurrencyStamp, cancellationToken);

    public Task SaveMaintenanceDecisionAsync(Asset asset, string expectedConcurrencyStamp, MaintenanceRecord record, CancellationToken cancellationToken = default)
        => UpdateAsync(asset, expectedConcurrencyStamp, cancellationToken);

    private static Asset Snapshot(Asset asset)
        => Asset.Rehydrate(
            asset.Id, asset.TenantId, asset.AssetTag, asset.Name, asset.Description, asset.Category,
            asset.OrganizationId, asset.Location, asset.Status, asset.AssignedUserId,
            asset.ActiveAssignmentId, asset.MaintenanceWorkflowInstanceId, asset.ConcurrencyStamp,
            asset.CreationTime, asset.LastModificationTime, asset.CreatorId, asset.LastModifierId);
}
