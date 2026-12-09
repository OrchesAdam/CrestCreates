using CrestCreates.Authorization.Abstractions;
using CrestCreates.Data.PalORM.Repositories;
using CrestCreates.Data.PalORM.UnitOfWork;
using CrestCreates.Domain.DataFilter;
using CrestCreates.Domain.Exceptions;
using CrestCreates.MultiTenancy.Abstract;
using CrestCreates.Sample.AssetManagement.Application;
using CrestCreates.Sample.AssetManagement.Domain.Entities;
using PalORM.PostgreSql;

namespace CrestCreates.Sample.AssetManagement.Persistence.PalOrm;

/// <summary>
/// P5 D1: <see cref="IAssetStore"/> 的 PalORM 薄适配——直映 <see cref="Asset"/> 聚合，
/// 不引入 Record/Mapper；写路径只经领域行为 + <see cref="PalOrmRepository{TEntity,TKey,TProvider}"/>，
/// 聚合子表（分配/维保）与主表共享同一受管事务（PORM-I02：必须有活动工作单元帧）。
/// </summary>
public sealed class PalOrmAssetStore : IAssetStore
{
    private readonly PalOrmUnitOfWork<PostgreSqlProvider> _unitOfWork;
    private readonly ICurrentTenant _currentTenant;
    private readonly ICurrentUser _currentUser;
    private readonly DataFilterState _dataFilterState;

    public PalOrmAssetStore(
        PalOrmUnitOfWork<PostgreSqlProvider> unitOfWork,
        ICurrentTenant currentTenant,
        ICurrentUser currentUser,
        DataFilterState dataFilterState)
    {
        _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
        _currentTenant = currentTenant ?? throw new ArgumentNullException(nameof(currentTenant));
        _currentUser = currentUser ?? throw new ArgumentNullException(nameof(currentUser));
        _dataFilterState = dataFilterState ?? throw new ArgumentNullException(nameof(dataFilterState));
    }

    /// <summary>生产 DDL 不随启动执行（PORM-I08）：业务表由版本化脚本
    /// （samples/AssetManagement/scripts/sql/asset_records_v1.sql）先行建好后启动宿主。</summary>
    public Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }

    public async Task AddAsync(Asset asset, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(asset);
        await CreateRepository().InsertAsync(asset, cancellationToken).ConfigureAwait(false);
    }

    public async Task<Asset?> GetAsync(string tenantId, Guid assetId, CancellationToken cancellationToken = default)
    {
        EnsureCurrentTenant(tenantId);
        return await CreateRepository().GetAsync(assetId, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<Asset>> ListAsync(string tenantId, CancellationToken cancellationToken = default)
    {
        EnsureCurrentTenant(tenantId);
        var assets = await CreateRepository().GetListAsync(cancellationToken).ConfigureAwait(false);
        // 与 SqliteAssetStore 的 ORDER BY AssetTag COLLATE BINARY, Id 契约同序。
        return assets
            .OrderBy(asset => asset.AssetTag, StringComparer.Ordinal)
            .ThenBy(asset => asset.Id)
            .ToArray();
    }

    public Task UpdateAsync(Asset asset, string expectedConcurrencyStamp, CancellationToken cancellationToken = default)
        => UpdateCoreAsync(asset, expectedConcurrencyStamp, cancellationToken);

    public async Task SaveAssignmentAsync(
        Asset asset, string expectedConcurrencyStamp, AssetAssignment assignment, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(assignment);
        await UpdateCoreAsync(asset, expectedConcurrencyStamp, cancellationToken).ConfigureAwait(false);
        await _unitOfWork.ExecuteAsync($"""
            INSERT INTO asset_assignments (id, tenant_id, asset_id, user_id, organization_id, assigned_at)
            VALUES ({assignment.Id}, {assignment.TenantId}, {assignment.AssetId}, {assignment.UserId}, {(object?)assignment.OrganizationId ?? DBNull.Value}, {assignment.AssignedAt})
            """, cancellationToken).ConfigureAwait(false);
    }

    public async Task SaveReturnAsync(
        Asset asset, string expectedConcurrencyStamp, Guid assignmentId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(asset);
        await UpdateCoreAsync(asset, expectedConcurrencyStamp, cancellationToken).ConfigureAwait(false);
        var returnedAt = DateTime.UtcNow;
        var affected = await _unitOfWork.ExecuteAsync($"""
            UPDATE asset_assignments SET returned_at = {returnedAt}
            WHERE id = {assignmentId} AND tenant_id = {asset.TenantId} AND asset_id = {asset.Id} AND returned_at IS NULL
            """, cancellationToken).ConfigureAwait(false);
        if (affected != 1)
            throw new InvalidOperationException($"Active assignment '{assignmentId}' was not found.");
    }

    public async Task SaveMaintenanceDecisionAsync(
        Asset asset, string expectedConcurrencyStamp, MaintenanceRecord record, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        await UpdateCoreAsync(asset, expectedConcurrencyStamp, cancellationToken).ConfigureAwait(false);
        await _unitOfWork.ExecuteAsync($"""
            INSERT INTO maintenance_records (id, tenant_id, asset_id, organization_id, workflow_instance_id, requested_by, completed_by, note, approved, completed_at)
            VALUES ({record.Id}, {record.TenantId}, {record.AssetId}, {(object?)record.OrganizationId ?? DBNull.Value}, {record.WorkflowInstanceId}, {record.RequestedBy}, {record.CompletedBy}, {record.Note}, {record.Approved}, {record.CompletedAt})
            """, cancellationToken).ConfigureAwait(false);
    }

    private PalOrmRepository<Asset, Guid, PostgreSqlProvider> CreateRepository()
        => new(_unitOfWork, _currentTenant, _currentUser, currentUserProvider: null, _dataFilterState);

    private async Task UpdateCoreAsync(Asset asset, string expectedConcurrencyStamp, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(asset);
        ArgumentException.ThrowIfNullOrEmpty(expectedConcurrencyStamp);
        // 仓储以实体当前戳作为条件写旧戳并在成功后轮换（R4-01）；调用方以
        // expectedConcurrencyStamp 声明其观测版本，这里先归位再交给仓储。
        asset.SetConcurrencyStamp(expectedConcurrencyStamp);
        try
        {
            await CreateRepository().UpdateAsync(asset, cancellationToken).ConfigureAwait(false);
        }
        catch (CrestConcurrencyException exception)
        {
            // IAssetStore 契约面（SqliteAssetStore 同文案）：0 行 = 已被修改或不在当前租户。
            throw new InvalidOperationException(
                $"Asset '{asset.Id}' was changed or is outside the current tenant.", exception);
        }
    }

    private void EnsureCurrentTenant(string tenantId)
    {
        if (string.IsNullOrEmpty(tenantId)
            || !string.Equals(tenantId, _currentTenant.Id, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Cannot read assets for tenant '{tenantId}' while the current tenant is '{_currentTenant.Id}'.");
        }
    }
}
