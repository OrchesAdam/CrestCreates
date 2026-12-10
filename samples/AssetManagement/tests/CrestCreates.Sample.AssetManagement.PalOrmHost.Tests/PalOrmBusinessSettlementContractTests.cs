using System.Text.Json;
using CrestCreates.Data.Abstractions;
using CrestCreates.Data.PalORM.UnitOfWork;
using CrestCreates.Domain.DomainEvents;
using CrestCreates.Domain.Repositories;
using CrestCreates.Runtime.Delivery.Abstractions.Messages;
using CrestCreates.Runtime.Delivery.Abstractions.Stores;
using CrestCreates.Sample.AssetManagement.Catalog.Domain;
using CrestCreates.Sample.AssetManagement.Host;
using CrestCreates.Sample.AssetManagement.Host.Json;
using CrestCreates.Sample.AssetManagement.Persistence.PalOrm;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using PalORM.PostgreSql;
using Xunit;

namespace CrestCreates.Sample.AssetManagement.PalOrmHost.Tests;

/// <summary>
/// G5-R1-03 验收：业务行 + 同事务 Outbox 与内核事务结算语义的组合证据。
/// 复用 P4a 的 Commit Unknown 两世界夹具（terminate backend = 服务端未提交；先行提交原生
/// 事务后再让结算失败 = 服务端已提交的**确定性结算结果**世界，模拟 COMMIT 确认丢失后的
/// 结算分支——这是结算语义证据，不是传输层 COMMIT 回执拦截测试）与内核通知失败路径：
/// Unknown 不发已提交通知、不自动重放业务；已确认提交后的通知失败保留提交事实与持久
/// Outbox，投递继续。进程 Kill 测试（<see cref="PalOrmBusinessCrashRecoveryTests"/>）保持不变。
/// </summary>
[Collection("palorm-host")]
public sealed class PalOrmBusinessSettlementContractTests
{
    private const string TenantA = "tenant-a";

    [Fact]
    public async Task Unknown_with_uncommitted_world_leaves_both_rows_absent()
    {
        await using var factory = new AssetPalOrmHostFactory();
        await factory.PrepareBusinessSchemaAsync();
        try
        {
            _ = factory.CreateClient();
            var code = $"P5-SET-UNK-A-{Guid.NewGuid():N}";

            var run = await RunUnknownAsync(factory, code, UnknownWorld.RetainsOldState);

            run.Outcome.Should().Be(UnitOfWorkTransactionOutcome.Unknown);
            run.NotificationOutcome.Should().Be(UnitOfWorkNotificationOutcome.None,
                "an unconfirmed commit must not run the committed-notification phase");
            BusinessCount(factory, code).Should().Be(0, "the unresolved transaction never committed the business row");
            RuntimeCount(factory, run.MessageId).Should().Be(0, "the outbox row rolled back with the business transaction");
        }
        finally
        {
            await factory.DisposeAsync();
            await factory.DropSchemasAsync();
        }
    }

    [Fact]
    public async Task Unknown_with_committed_world_preserves_both_rows()
    {
        await using var factory = new AssetPalOrmHostFactory();
        await factory.PrepareBusinessSchemaAsync();
        try
        {
            _ = factory.CreateClient();
            var code = $"P5-SET-UNK-B-{Guid.NewGuid():N}";

            var run = await RunUnknownAsync(factory, code, UnknownWorld.ContainsNewState);

            run.Outcome.Should().Be(UnitOfWorkTransactionOutcome.Unknown,
                "the lost COMMIT acknowledgement must never be reported as Committed or RolledBack");
            BusinessCount(factory, code).Should().Be(1,
                "the server persisted the business row even though the caller saw a failure");
            RuntimeCount(factory, run.MessageId).Should().Be(1,
                "the outbox row is durable and must not be replayed by the caller");

            (await WaitForOutboxDeliveredAsync(factory, run.MessageId)).Should().BeTrue(
                "a fresh delivery pass must recover the committed durable fact");
            EffectCount(factory, run.MessageId).Should().Be(1);
            BusinessCount(factory, code).Should().Be(1, "recovery must not replay the original business write");
        }
        finally
        {
            await factory.DisposeAsync();
            await factory.DropSchemasAsync();
        }
    }

    [Fact]
    public async Task Unknown_does_not_publish_committed_notification()
    {
        var publisher = new RecordingDomainEventPublisher();
        await using var factory = new AssetPalOrmHostFactory(testServices: services =>
        {
            services.RemoveAll<IDomainEventPublisher>();
            services.AddSingleton<IDomainEventPublisher>(publisher);
        });
        await factory.PrepareBusinessSchemaAsync();
        try
        {
            _ = factory.CreateClient();
            var code = $"P5-SET-NOTIFY-{Guid.NewGuid():N}";

            // The harshest world: the server committed, yet no committed notification may escape.
            var run = await RunUnknownAsync(factory, code, UnknownWorld.ContainsNewState, trackProbe: true);

            run.NotificationOutcome.Should().Be(UnitOfWorkNotificationOutcome.None);
            publisher.Published.Should().BeEmpty(
                "an unconfirmed commit must not emit post-commit notifications even when the server persisted");
            run.Probe!.DomainEvents.Should().ContainSingle(
                "the unpublished event queue must not be cleared by an unknown outcome");
        }
        finally
        {
            await factory.DisposeAsync();
            await factory.DropSchemasAsync();
        }
    }

    [Fact]
    public async Task Confirmed_commit_with_notification_failure_preserves_outbox()
    {
        await using var factory = new AssetPalOrmHostFactory(testServices: services =>
        {
            services.RemoveAll<IDomainEventPublisher>();
            services.AddSingleton<IDomainEventPublisher>(new ThrowingDomainEventPublisher());
        });
        await factory.PrepareBusinessSchemaAsync();
        try
        {
            _ = factory.CreateClient();
            var code = $"P5-SET-NOTIFY-FAIL-{Guid.NewGuid():N}";
            string messageId;
            SettlementProbeEntity probe;

            using (var scope = factory.Services.CreateScope())
            {
                SetIdentity(scope);
                var manager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
                await using var work = manager.BeginScope();
                await work.StartAsync();
                var repository = scope.ServiceProvider.GetRequiredService<ICrestRepositoryBase<AssetCatalogEntry, Guid>>();
                var entry = new AssetCatalogEntry { Code = code, Name = "confirmed commit" };
                await repository.InsertAsync(entry);
                messageId = $"asset.record-changed:{entry.Id:N}";
                await scope.ServiceProvider.GetRequiredService<AssetOutboxAppender>()
                    .AppendAsync(CreateMessage(messageId, entry.Id, code), CancellationToken.None);

                var unit = (PalOrmUnitOfWork<PostgreSqlProvider>)work.UnitOfWork;
                probe = new SettlementProbeEntity();
                probe.Add(new SettlementProbeEvent(DateTime.UtcNow));
                unit.TrackEntity(probe);

                var act = () => work.CompleteAsync();

                await act.Should().ThrowAsync<UnitOfWorkPostCommitNotificationException>(
                    "a post-commit notification failure is reported without disguising the committed transaction");
                work.TransactionOutcome.Should().Be(UnitOfWorkTransactionOutcome.Committed,
                    "the confirmed commit must survive the notification failure");
                work.NotificationOutcome.Should().Be(UnitOfWorkNotificationOutcome.Failed);
                probe.DomainEvents.Should().ContainSingle("the failed notification keeps the pending event queue");
            }

            BusinessCount(factory, code).Should().Be(1, "the business row was committed before the notification failed");
            RuntimeCount(factory, messageId).Should().Be(1, "the durable outbox row survives the notification failure");
            (await WaitForOutboxDeliveredAsync(factory, messageId)).Should().BeTrue(
                "durable delivery continues independently of the failed in-process notification");
            EffectCount(factory, messageId).Should().Be(1);
        }
        finally
        {
            await factory.DisposeAsync();
            await factory.DropSchemasAsync();
        }
    }

    private static async Task<SettlementRun> RunUnknownAsync(
        AssetPalOrmHostFactory factory, string code, UnknownWorld world, bool trackProbe = false)
    {
        using var scope = factory.Services.CreateScope();
        SetIdentity(scope);
        var manager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
        UnitOfWorkTransactionOutcome outcome;
        UnitOfWorkNotificationOutcome notificationOutcome;
        SettlementProbeEntity? probe = null;
        string messageId;

        // B3 framing constraint: Begin/Start/Complete/Dispose stay in one async frame; only
        // the observable values escape to the caller.
        await using (var work = manager.BeginScope())
        {
            await work.StartAsync();
            var repository = scope.ServiceProvider.GetRequiredService<ICrestRepositoryBase<AssetCatalogEntry, Guid>>();
            var entry = new AssetCatalogEntry { Code = code, Name = "settlement unknown" };
            await repository.InsertAsync(entry);
            messageId = $"asset.record-changed:{entry.Id:N}";
            await scope.ServiceProvider.GetRequiredService<AssetOutboxAppender>()
                .AppendAsync(CreateMessage(messageId, entry.Id, code), CancellationToken.None);

            var unit = (PalOrmUnitOfWork<PostgreSqlProvider>)work.UnitOfWork;
            if (trackProbe)
            {
                probe = new SettlementProbeEntity();
                probe.Add(new SettlementProbeEvent(DateTime.UtcNow));
                unit.TrackEntity(probe);
            }

            switch (world)
            {
                case UnknownWorld.RetainsOldState:
                    var backendPid = await unit.ScalarAsync<int>($"SELECT pg_backend_pid()");
                    await TerminateBackendAsync(factory, backendPid);
                    break;
                case UnknownWorld.ContainsNewState:
                    await unit.NativeTransaction!.CommitAsync();
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(world), world, null);
            }

            var complete = () => work.CompleteAsync();
            await complete.Should().ThrowAsync<Exception>(
                "the settlement must not report success when the commit outcome cannot be confirmed");

            outcome = work.TransactionOutcome;
            notificationOutcome = work.NotificationOutcome;
        }

        return new SettlementRun(outcome, notificationOutcome, messageId, probe);
    }

    private enum UnknownWorld
    {
        RetainsOldState,
        ContainsNewState
    }

    private sealed record SettlementRun(
        UnitOfWorkTransactionOutcome Outcome,
        UnitOfWorkNotificationOutcome NotificationOutcome,
        string MessageId,
        SettlementProbeEntity? Probe);

    private sealed class SettlementProbeEntity : IHasDomainEvents
    {
        private readonly List<IDomainEvent> _events = [];

        public IReadOnlyCollection<IDomainEvent> DomainEvents => _events;

        public void ClearDomainEvents() => _events.Clear();

        public void Add(IDomainEvent domainEvent) => _events.Add(domainEvent);
    }

    private sealed record SettlementProbeEvent(DateTime OccurredOn) : IDomainEvent;

    private sealed class RecordingDomainEventPublisher : IDomainEventPublisher
    {
        public List<IDomainEvent> Published { get; } = [];

        public Task PublishAsync(IDomainEvent domainEvent, CancellationToken cancellationToken = default)
        {
            Published.Add(domainEvent);
            return Task.CompletedTask;
        }

        public Task PublishAsync<TEvent>(TEvent domainEvent, CancellationToken cancellationToken = default)
            where TEvent : IDomainEvent
        {
            Published.Add(domainEvent);
            return Task.CompletedTask;
        }
    }

    private sealed class ThrowingDomainEventPublisher : IDomainEventPublisher
    {
        public Task PublishAsync(IDomainEvent domainEvent, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("notification transport failure");

        public Task PublishAsync<TEvent>(TEvent domainEvent, CancellationToken cancellationToken = default)
            where TEvent : IDomainEvent
            => throw new InvalidOperationException("notification transport failure");
    }

    private static void SetIdentity(IServiceScope scope)
        => scope.ServiceProvider.GetRequiredService<AssetExecutionIdentity>().Set(TenantA, "p5-settlement");

    private static OutboxMessage CreateMessage(string messageId, Guid entryId, string code)
    {
        var metadata = OutboxMessageMetadataCanonicalizer.Normalize(new OutboxMessageMetadata
        {
            MessageId = messageId,
            TenantId = TenantA,
            ContractId = AssetRecordChangedEvent.ContractId,
            EventName = AssetRecordChangedEvent.ContractId,
            RequiredConsumerIds = [],
            CreatedAt = DateTimeOffset.UtcNow,
            OccurredAt = DateTimeOffset.UtcNow
        });
        var payload = JsonSerializer.SerializeToUtf8Bytes(
            new AssetRecordChangedEvent
            {
                MessageId = messageId,
                AssetId = entryId,
                TenantId = TenantA,
                Code = code
            },
            AssetHostJsonContext.Default.AssetRecordChangedEvent);
        return new OutboxMessage
        {
            Metadata = metadata,
            Payload = payload,
            Integrity = OutboxMessageIntegrity.Compute(metadata, payload)
        };
    }

    private static async Task TerminateBackendAsync(AssetPalOrmHostFactory factory, int backendPid)
    {
        await using var connection = new NpgsqlConnection(
            new NpgsqlConnectionStringBuilder(factory.ServerConnectionString) { Pooling = false }.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT pg_terminate_backend(@pid)";
        command.Parameters.AddWithValue("pid", backendPid);
        await command.ExecuteScalarAsync();
    }

    private async Task<bool> WaitForOutboxDeliveredAsync(AssetPalOrmHostFactory factory, string messageId)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (RuntimeScalar(factory,
                    "select count(*) from runtime_outbox_messages where message_id = @id and status = 2 and attempt_count >= 1",
                    ("id", messageId)) == 1)
            {
                return true;
            }

            await Task.Delay(100);
        }

        return false;
    }

    private static long BusinessCount(AssetPalOrmHostFactory factory, string code)
        => Scalar(factory.BusinessConnectionString,
            "select count(*) from asset_catalog_entries where code = @code", ("code", code));

    private static long RuntimeCount(AssetPalOrmHostFactory factory, string messageId)
        => RuntimeScalar(factory,
            "select count(*) from runtime_outbox_messages where message_id = @id", ("id", messageId));

    private static long EffectCount(AssetPalOrmHostFactory factory, string messageId)
        => Scalar(factory.BusinessConnectionString,
            "select count(*) from asset_record_change_effects where message_id = @id", ("id", messageId));

    private static long RuntimeScalar(
        AssetPalOrmHostFactory factory, string sql, params (string Name, object? Value)[] parameters)
        => Scalar(new NpgsqlConnectionStringBuilder(factory.BusinessConnectionString)
        {
            SearchPath = factory.RuntimeSchema
        }.ConnectionString, sql, parameters);

    private static long Scalar(string connectionString, string sql, params (string Name, object? Value)[] parameters)
    {
        using var connection = new NpgsqlConnection(connectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return Convert.ToInt64(command.ExecuteScalar());
    }
}
