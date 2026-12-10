using CrestCreates.Data.Abstractions;
using CrestCreates.Data.PalORM.UnitOfWork;
using CrestCreates.Domain.Repositories;
using CrestCreates.Runtime.Delivery.Abstractions.Messages;
using CrestCreates.Runtime.Delivery.Abstractions.Stores;
using CrestCreates.Runtime.Persistence.PostgreSql;
using CrestCreates.Sample.AssetManagement.Catalog.Domain;
using CrestCreates.Sample.AssetManagement.Persistence.PalOrm;
using CrestCreates.TestServices;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace CrestCreates.Sample.AssetManagement.PalOrmHost.Tests;

[CollectionDefinition("palorm-host")]
public sealed class PalOrmHostCollection;

/// <summary>
/// P5 S3/S4: Outbox 共享事务组合——业务写入与 outbox 追加在同一 PalORM 受管事务内，
/// lease/borrower 只在该窗口签发/借出；提交两行一致、回滚零残留、窗口外确定性拒绝。
/// </summary>
[Collection("palorm-host")]
public sealed class PalOrmBusinessOutboxCompositionTests : IAsyncLifetime
{
    private const string TenantA = "tenant-a";
    private const string ContractId = "asset.record-changed/v1";

    private readonly AssetPalOrmHostFactory _factory = new();

    public async Task InitializeAsync()
    {
        await _factory.PrepareBusinessSchemaAsync();
        using var client = _factory.CreateClient();
        // Host startup applies the runtime persistence migrations (outbox table) in the runtime schema.
        _ = client;
    }

    public async Task DisposeAsync()
    {
        await _factory.DisposeAsync();
        await _factory.DropSchemasAsync();
    }

    [Fact]
    public async Task Commit_persists_the_business_row_and_the_outbox_row_together()
    {
        var message = CreateMessage("p5-outbox-commit");
        var code = $"P5-OUT-{Guid.NewGuid():N}";

        await InWorkAsync(async scope =>
        {
            var repository = scope.ServiceProvider.GetRequiredService<ICrestRepositoryBase<AssetCatalogEntry, Guid>>();
            await repository.InsertAsync(new AssetCatalogEntry { Code = code, Name = "outbox commit" });
            var result = await scope.ServiceProvider.GetRequiredService<AssetOutboxAppender>()
                .AppendAsync(message, CancellationToken.None);
            result.Should().Be(OutboxAppendResult.Appended);
        });

        BusinessScalar(
            "SELECT COUNT(*) FROM asset_catalog_entries WHERE code = @code AND tenant_id = @tenant",
            ("code", code), ("tenant", TenantA)).Should().Be(1);
        RuntimeScalar(
            "SELECT COUNT(*) FROM runtime_outbox_messages WHERE message_id = @id",
            ("id", message.Metadata.MessageId)).Should().Be(1,
            "the outbox append must commit atomically with the business row");
    }

    [Fact]
    public async Task Rollback_leaves_no_business_or_outbox_residue()
    {
        var message = CreateMessage("p5-outbox-rollback");
        var code = $"P5-OUT-RB-{Guid.NewGuid():N}";

        await InWorkAsync(async scope =>
        {
            var repository = scope.ServiceProvider.GetRequiredService<ICrestRepositoryBase<AssetCatalogEntry, Guid>>();
            await repository.InsertAsync(new AssetCatalogEntry { Code = code, Name = "outbox rollback" });
            await scope.ServiceProvider.GetRequiredService<AssetOutboxAppender>()
                .AppendAsync(message, CancellationToken.None);
        }, complete: false);

        BusinessScalar(
            "SELECT COUNT(*) FROM asset_catalog_entries WHERE code = @code",
            ("code", code)).Should().Be(0, "the rolled-back business row must not persist");
        RuntimeScalar(
            "SELECT COUNT(*) FROM runtime_outbox_messages WHERE message_id = @id",
            ("id", message.Metadata.MessageId)).Should().Be(0,
            "the outbox row must roll back with the business transaction");
    }

    [Fact]
    public async Task Append_outside_the_managed_window_is_rejected()
    {
        using var scope = _factory.Services.CreateScope();
        var appender = scope.ServiceProvider.GetRequiredService<AssetOutboxAppender>();

        var act = () => appender.AppendAsync(CreateMessage("p5-outbox-outside"), CancellationToken.None).AsTask();

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*active PalORM unit-of-work transaction*");
    }

    [Fact]
    public async Task Lease_lapses_with_the_window_and_the_borrower_stops_handing_out_the_transaction()
    {
        using var scope = _factory.Services.CreateScope();
        SetIdentity(scope);
        var manager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
        var leaseProvider = (IUnitOfWorkTransactionLeaseProvider)scope.ServiceProvider
            .GetRequiredService<PalOrmUnitOfWork<PalORM.PostgreSql.PostgreSqlProvider>>();
        var borrower = scope.ServiceProvider.GetRequiredService<IPalOrmTransactionBorrower>();

        UnitOfWorkTransactionLease? lease = null;
        bool borrowedInsideWindow;
        await using (var work = manager.BeginScope())
        {
            await work.StartAsync();
            leaseProvider.TryAcquireCurrentLease(out lease).Should().BeTrue();
            lease.Should().NotBeNull();
            lease!.IsValid.Should().BeTrue();
            lease.Resource.Provider.Should().Be(OrmProvider.PalORM);
            borrowedInsideWindow = borrower.TryBorrow(lease, out var transaction) && transaction is not null;
            await work.CompleteAsync();
        }

        borrowedInsideWindow.Should().BeTrue("the owner window may borrow its own managed transaction");
        lease!.IsValid.Should().BeFalse("the lease lapses when the unit of work window completes");
        borrower.TryBorrow(lease, out var afterWindow).Should().BeFalse(
            "a lapsed lease must never borrow the transaction again");
        afterWindow.Should().BeNull();
    }

    [Fact]
    public async Task A_writer_bound_to_another_database_rejects_the_borrowed_transaction()
    {
        var foreignDatabase = new NpgsqlConnectionStringBuilder(_factory.BusinessConnectionString)
        {
            Database = "crest_p5_foreign_runtime",
            SearchPath = string.Empty
        }.ConnectionString;
        var runtimeServices = new ServiceCollection();
        runtimeServices.AddCrestCreatesPostgreSqlRuntimePersistence(new PostgreSqlRuntimePersistenceOptions
        {
            ConnectionString = foreignDatabase,
            Schema = _factory.RuntimeSchema
        });
        await using var runtimeProvider = runtimeServices.BuildServiceProvider();
        var foreignWriter = runtimeProvider.GetRequiredService<IPostgreSqlOutboxAppender>();

        using var scope = _factory.Services.CreateScope();
        SetIdentity(scope);
        var manager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
        var leaseProvider = (IUnitOfWorkTransactionLeaseProvider)scope.ServiceProvider
            .GetRequiredService<PalOrmUnitOfWork<PalORM.PostgreSql.PostgreSqlProvider>>();
        var borrower = scope.ServiceProvider.GetRequiredService<IPalOrmTransactionBorrower>();

        await using var work = manager.BeginScope();
        await work.StartAsync();
        leaseProvider.TryAcquireCurrentLease(out var lease).Should().BeTrue();
        borrower.TryBorrow(lease!, out var transaction).Should().BeTrue();
        var npgsqlTransaction = transaction.Should().BeOfType<NpgsqlTransaction>().Subject;

        var act = () => foreignWriter.AppendAsync(npgsqlTransaction, CreateMessage("p5-outbox-foreign-db")).AsTask();

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*fixed PostgreSQL runtime database*");
        await work.CompleteAsync();
    }

    private async Task InWorkAsync(Func<IServiceScope, Task> body, bool complete = true)
    {
        using var scope = _factory.Services.CreateScope();
        SetIdentity(scope);
        var manager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
        await using var work = manager.BeginScope();
        await work.StartAsync();
        await body(scope);
        if (complete)
        {
            await work.CompleteAsync();
        }
    }

    private static void SetIdentity(IServiceScope scope)
        => scope.ServiceProvider.GetRequiredService<CrestCreates.Sample.AssetManagement.Host.AssetExecutionIdentity>()
            .Set(TenantA, "p5-manager");

    private static OutboxMessage CreateMessage(string messageId)
    {
        var metadata = OutboxMessageMetadataCanonicalizer.Normalize(new OutboxMessageMetadata
        {
            MessageId = messageId,
            TenantId = TenantA,
            ContractId = ContractId,
            EventName = ContractId,
            RequiredConsumerIds = [],
            CreatedAt = DateTimeOffset.UtcNow,
            OccurredAt = DateTimeOffset.UtcNow
        });
        var payload = System.Text.Encoding.UTF8.GetBytes("""{"assetId":"p5"}""");
        return new OutboxMessage
        {
            Metadata = metadata,
            Payload = payload,
            Integrity = OutboxMessageIntegrity.Compute(metadata, payload)
        };
    }

    private long BusinessScalar(string sql, params (string Name, object? Value)[] parameters)
        => Scalar(_factory.BusinessConnectionString, sql, parameters);

    private long RuntimeScalar(string sql, params (string Name, object? Value)[] parameters)
        => Scalar(new NpgsqlConnectionStringBuilder(_factory.BusinessConnectionString)
        {
            SearchPath = _factory.RuntimeSchema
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

/// <summary>
/// P5 S4 拒绝矩阵：异库组合与 CAP 在场均为启动期确定性拒绝；
/// 「无 lease」与「过期 lease」负控由 <see cref="PalOrmBusinessOutboxCompositionTests"/> 覆盖。
/// </summary>
[Collection("palorm-host")]
public sealed class PalOrmBusinessOutboxRejectionMatrixTests
{
    [Fact]
    public async Task Cross_database_host_composition_is_rejected_at_startup()
    {
        var server = ExternalTestServices.RequiredConnectionString(
            "ASSET_MANAGEMENT_RUNTIME_CONNECTION_STRING", "PostgreSQL 16");
        var foreignBusinessDatabase = new NpgsqlConnectionStringBuilder(server)
        {
            Database = "crest_p5_foreign_business",
            Pooling = false
        }.ConnectionString;
        await using var factory = new AssetPalOrmHostFactory(
            palOrmConnectionStringOverride: foreignBusinessDatabase);

        Action act = () => factory.CreateClient();
        var exception = act.Should().Throw<Exception>().Which;

        exception.ToString().Should().Contain(
            "same PostgreSQL database",
            "a PalORM business database on another database must be rejected before the host starts");
        await factory.DropSchemasAsync();
    }

    [Fact]
    public async Task Cap_presence_is_rejected_at_startup_in_palorm_mode()
    {
        await using var factory = new AssetPalOrmHostFactory(composeCap: true);

        Action act = () => factory.CreateClient();
        var exception = act.Should().Throw<Exception>().Which;

        exception.ToString().Should().Contain(
            "PalORM and CAP cannot be composed",
            "the CAP readiness validator being present must be rejected before the host serves");
        await factory.DropSchemasAsync();
    }
}
