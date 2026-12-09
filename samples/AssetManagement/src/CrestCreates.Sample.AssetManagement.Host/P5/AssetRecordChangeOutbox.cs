using System.Text.Json;
using CrestCreates.Data.Abstractions;
using CrestCreates.Domain.Repositories;
using CrestCreates.MultiTenancy.Abstract;
using CrestCreates.Runtime.Delivery.Abstractions.Handlers;
using CrestCreates.Runtime.Delivery.Abstractions.Messages;
using CrestCreates.Sample.AssetManagement.Catalog.Domain;
using CrestCreates.Sample.AssetManagement.Host.Json;
using CrestCreates.Sample.AssetManagement.Persistence.PalOrm;
using Npgsql;

namespace CrestCreates.Sample.AssetManagement.Host;

/// <summary>
/// P5 D5: 最小同请求 Outbox 契约——参考数据变更事实。消息号由业务行键派生
/// （<c>asset.record-changed:{entryId}</c>），保证同一次业务写只有一条持久事实。
/// </summary>
public sealed record AssetRecordChangedEvent
{
    public const string ContractId = "asset.record-changed/v1";

    public required string MessageId { get; init; }
    public required Guid AssetId { get; init; }
    public required string TenantId { get; init; }
    public required string Code { get; init; }
}

public sealed record AssetRecordChangeOutcome(Guid EntryId, string MessageId);

/// <summary>
/// P5 S5 崩溃注入 seam（仅受管测试宿主启用；Native 发布不带环境变量即无行为）。
/// 在指定切点写就绪标记并阻塞请求线程，由父进程 kill 进程树；未启用时发 seam 头即失败，
/// 防止生产误配置造成静默挂起。
/// </summary>
public sealed class AssetRecordChangeSeam
{
    public const string BeforeCommit = "before-commit";
    public const string AfterCommit = "after-commit";

    private const string EnabledVariable = "ASSET_MANAGEMENT_P5_CRASH_SEAMS";
    private const string MarkerVariable = "ASSET_MANAGEMENT_P5_CRASH_MARKER";

    public void Emit(string? requestedPoint, string point)
    {
        if (!string.Equals(requestedPoint, point, StringComparison.Ordinal))
        {
            return;
        }

        if (!string.Equals(Environment.GetEnvironmentVariable(EnabledVariable), "1", StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "The P5 crash seam is not enabled in this host; refusing to block the request.");
        }

        var marker = Environment.GetEnvironmentVariable(MarkerVariable);
        if (string.IsNullOrWhiteSpace(marker))
        {
            throw new InvalidOperationException(
                "ASSET_MANAGEMENT_P5_CRASH_MARKER is required when a P5 crash seam is requested.");
        }

        File.WriteAllText(marker, point);
        Thread.Sleep(Timeout.Infinite);
    }
}

public sealed record AssetRecordChangeStoreOptions(string ConnectionString);

public enum AssetRecordChangeEffectResult
{
    Inserted,
    Duplicate,
    Conflict
}

/// <summary>
/// 消费效果回执（效果恰好一次的幂等锚点）：主键 message_id + on conflict do nothing 即 CAS；
/// 重复投递返回 Duplicate，同号不同内容返回 Conflict。
/// </summary>
public sealed class AssetRecordChangeEffectStore(AssetRecordChangeStoreOptions options)
{
    public async Task<AssetRecordChangeEffectResult> RecordAsync(
        string messageId,
        string tenantId,
        Guid assetId,
        DateTimeOffset recordedAt,
        CancellationToken cancellationToken = default)
    {
        await using var connection = new NpgsqlConnection(options.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using (var insert = connection.CreateCommand())
        {
            insert.CommandText =
                "insert into asset_record_change_effects (message_id, tenant_id, asset_id, recorded_at) " +
                "values (@id, @tenant, @asset, @at) on conflict (message_id) do nothing;";
            insert.Parameters.AddWithValue("id", messageId);
            insert.Parameters.AddWithValue("tenant", tenantId);
            insert.Parameters.AddWithValue("asset", assetId);
            insert.Parameters.AddWithValue("at", recordedAt);
            if (await insert.ExecuteNonQueryAsync(cancellationToken) == 1)
            {
                return AssetRecordChangeEffectResult.Inserted;
            }
        }

        await using var read = connection.CreateCommand();
        read.CommandText = "select tenant_id, asset_id from asset_record_change_effects where message_id = @id;";
        read.Parameters.AddWithValue("id", messageId);
        await using var reader = await read.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return AssetRecordChangeEffectResult.Conflict;
        }

        return string.Equals(reader.GetString(0), tenantId, StringComparison.Ordinal) && reader.GetGuid(1) == assetId
            ? AssetRecordChangeEffectResult.Duplicate
            : AssetRecordChangeEffectResult.Conflict;
    }
}

public sealed class AssetRecordChangedOutboxHandler(AssetRecordChangeEffectStore effects) : IOutboxDeliveryHandler
{
    public string ContractId => AssetRecordChangedEvent.ContractId;

    public async ValueTask<OutboxDeliveryOutcome> HandleAsync(
        OutboxDeliveryContext context, CancellationToken cancellationToken = default)
    {
        var metadata = context.Message.Metadata;
        if (!string.Equals(metadata.ContractId, ContractId, StringComparison.Ordinal)
            || metadata.EventVersion != 1
            || string.IsNullOrEmpty(metadata.TenantId))
        {
            return OutboxDeliveryOutcome.Conflict;
        }

        AssetRecordChangedEvent? payload;
        try
        {
            payload = JsonSerializer.Deserialize(
                context.Message.Payload, AssetHostJsonContext.Default.AssetRecordChangedEvent);
        }
        catch (JsonException)
        {
            return OutboxDeliveryOutcome.Conflict;
        }

        if (payload is null
            || !string.Equals(payload.MessageId, metadata.MessageId, StringComparison.Ordinal)
            || !string.Equals(payload.TenantId, metadata.TenantId, StringComparison.Ordinal))
        {
            return OutboxDeliveryOutcome.Conflict;
        }

        var result = await effects.RecordAsync(
            payload.MessageId, payload.TenantId, payload.AssetId, metadata.OccurredAt, cancellationToken);
        return result switch
        {
            AssetRecordChangeEffectResult.Inserted => OutboxDeliveryOutcome.Accepted,
            AssetRecordChangeEffectResult.Duplicate => OutboxDeliveryOutcome.Duplicate,
            _ => OutboxDeliveryOutcome.Conflict
        };
    }
}

/// <summary>
/// 同请求组合：业务行插入与 Outbox 追加在同一 PalORM 受管窗口/事务内提交
/// （B3 帧约束：BeginScope/Start/Complete 同一 async 帧）。
/// </summary>
public sealed class AssetRecordChangeRecorder(
    IUnitOfWorkManager unitOfWorkManager,
    ICrestRepositoryBase<AssetCatalogEntry, Guid> repository,
    AssetOutboxAppender appender,
    IOutboxMessageFactory messageFactory,
    ICurrentTenant currentTenant,
    AssetRecordChangeSeam seam)
{
    public async Task<AssetRecordChangeOutcome> RecordAsync(
        string code, string name, string? crashSeam, CancellationToken cancellationToken = default)
    {
        var tenantId = currentTenant.Id
            ?? throw new InvalidOperationException("The asset record-change probe requires a tenant execution identity.");

        await using var work = unitOfWorkManager.BeginScope();
        await work.StartAsync(cancellationToken);
        var entry = new AssetCatalogEntry { Code = code, Name = name };
        await repository.InsertAsync(entry, cancellationToken);

        var messageId = $"asset.record-changed:{entry.Id:N}";
        var occurredAt = DateTimeOffset.UtcNow;
        var metadata = new OutboxMessageMetadata
        {
            MessageId = messageId,
            TenantId = tenantId,
            ContractId = AssetRecordChangedEvent.ContractId,
            PayloadTypeId = AssetRecordChangedEvent.ContractId,
            EventName = AssetRecordChangedEvent.ContractId,
            EventVersion = 1,
            RequiredConsumerIds = [],
            OccurredAt = occurredAt,
            CreatedAt = occurredAt
        };
        var payload = new AssetRecordChangedEvent
        {
            MessageId = messageId,
            AssetId = entry.Id,
            TenantId = tenantId,
            Code = code
        };
        await appender.AppendAsync(
            messageFactory.Create(metadata, payload, AssetHostJsonContext.Default.AssetRecordChangedEvent),
            cancellationToken);

        seam.Emit(crashSeam, AssetRecordChangeSeam.BeforeCommit);
        await work.CompleteAsync(cancellationToken);
        seam.Emit(crashSeam, AssetRecordChangeSeam.AfterCommit);
        return new AssetRecordChangeOutcome(entry.Id, messageId);
    }

    /// <summary>回滚负控（金链轨 3）：同一窗口内写入业务行与 Outbox 后显式回滚，两侧零残留。</summary>
    public async Task<AssetRecordChangeOutcome> RecordAndRollbackAsync(
        string code, string name, CancellationToken cancellationToken = default)
    {
        var tenantId = currentTenant.Id
            ?? throw new InvalidOperationException("The asset record-change probe requires a tenant execution identity.");

        await using var work = unitOfWorkManager.BeginScope();
        await work.StartAsync(cancellationToken);
        var entry = new AssetCatalogEntry { Code = code, Name = name };
        await repository.InsertAsync(entry, cancellationToken);

        var messageId = $"asset.record-changed:{entry.Id:N}";
        var occurredAt = DateTimeOffset.UtcNow;
        var metadata = new OutboxMessageMetadata
        {
            MessageId = messageId,
            TenantId = tenantId,
            ContractId = AssetRecordChangedEvent.ContractId,
            PayloadTypeId = AssetRecordChangedEvent.ContractId,
            EventName = AssetRecordChangedEvent.ContractId,
            EventVersion = 1,
            RequiredConsumerIds = [],
            OccurredAt = occurredAt,
            CreatedAt = occurredAt
        };
        var payload = new AssetRecordChangedEvent
        {
            MessageId = messageId,
            AssetId = entry.Id,
            TenantId = tenantId,
            Code = code
        };
        await appender.AppendAsync(
            messageFactory.Create(metadata, payload, AssetHostJsonContext.Default.AssetRecordChangedEvent),
            cancellationToken);

        await work.RollbackAsync(cancellationToken);
        return new AssetRecordChangeOutcome(entry.Id, messageId);
    }
}
