using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Data.Abstractions;
using CrestCreates.Data.PalORM.Extensions;
using CrestCreates.Data.PalORM.UnitOfWork;
using CrestCreates.Domain.DomainEvents;
using CrestCreates.Domain.Entities;
using CrestCreates.Domain.UnitOfWork;
using CrestCreates.TestServices;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using PalORM;
using PalORM.PostgreSql;
using Xunit;

namespace CrestCreates.IntegrationTests;

/// <summary>
/// PalORM UoW Provider 真实 PostgreSQL 故障语义（Issue #197 P2 / G2 修订）：
/// 受管会话断线 fail-closed 且零落库、丢弃事务不得报告已提交、Dispose 与 begin 并发保证
/// 连接最终回收、提交已确认后的清理失败保留 Committed 事实且无第二次写入。
/// 使用专属实例（CREST_PALORM_TEST_PG_CONNECTION，见 infra/README.md），独立 schema 隔离。
/// </summary>
public sealed class PalOrmUnitOfWorkFaultTests : IAsyncLifetime
{
    private readonly string _postgres = ExternalTestServices.RequiredConnectionString(
        "CREST_PALORM_TEST_PG_CONNECTION", "PostgreSQL 16");

    private readonly string _schemaName = $"palormf_{Guid.NewGuid():N}";
    private readonly RecordingDomainEventPublisher _publisher = new();
    private ServiceProvider _provider = null!;

    private string ConnectionString =>
        $"{_postgres};Search Path={_schemaName};Application Name=crest-palorm-uow-probe;Pooling=false";

    private DbOptions CreateOptions() => new()
    {
        ConnectionString = ConnectionString,
        ConnectionTimeout = TimeSpan.FromSeconds(5),
        CommandTimeout = TimeSpan.FromSeconds(5),
        MaxRetries = 0,
        CircuitBreakerThreshold = 0
    };

    public async Task InitializeAsync()
    {
        await using (var connection = new NpgsqlConnection(_postgres))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText =
                $"""CREATE SCHEMA IF NOT EXISTS "{_schemaName}"; CREATE TABLE IF NOT EXISTS "{_schemaName}".palorm_uow_probe (id uuid PRIMARY KEY, note text NOT NULL);""";
            await command.ExecuteNonQueryAsync();
        }

        _provider = BuildProvider<PostgreSqlProvider>();
    }

    public async Task DisposeAsync()
    {
        await _provider.DisposeAsync();
        await using var connection = new NpgsqlConnection(_postgres);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"DROP SCHEMA IF EXISTS \"{_schemaName}\" CASCADE";
        await command.ExecuteNonQueryAsync();
    }

    private ServiceProvider BuildProvider<TProvider>()
        where TProvider : IDbProvider
    {
        var services = new ServiceCollection();
        services.AddSingleton<IDomainEventPublisher>(_publisher);
        services.AddUnitOfWork();
        services.AddPalOrmUnitOfWork<TProvider>(
            _ => CreateOptions(),
            new UnitOfWorkProviderCapabilities
            {
                SupportedIsolationLevels = new[]
                {
                    IsolationLevel.ReadCommitted,
                    IsolationLevel.RepeatableRead,
                    IsolationLevel.Serializable
                }
            });
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task Writes_after_backend_termination_fail_inside_the_managed_session_and_land_nothing()
    {
        var armedRowId = Guid.NewGuid();
        var escapedRowId = Guid.NewGuid();

        using var scope = _provider.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();

        var unitOfWorkScope = manager.BeginScope();
        await unitOfWorkScope.StartAsync();
        var session = GetSession<PostgreSqlProvider>(unitOfWorkScope);
        session.IsManagedSession.Should().BeTrue(
            "the adapter must consume the P1 managed-session seam instead of a regular auto-reconnecting session");
        var lease = session.ManagedLease;
        lease.Should().NotBeNull("the borrowed session must publish its managed lease");
        lease!.Transaction.Should().BeSameAs(
            ((PalOrmUnitOfWork<PostgreSqlProvider>)unitOfWorkScope.UnitOfWork).ManagedTransactionHandle,
            "the lease must bind the very transaction the unit of work owns");
        await session.ExecuteAsync(
            $"INSERT INTO palorm_uow_probe (id, note) VALUES ({armedRowId}, {"armed"})");

        var backendPid = await session.ScalarAsync<int>($"SELECT pg_backend_pid()");
        await TerminateBackend(backendPid);

        var first = async () => await session.ExecuteAsync(
            $"INSERT INTO palorm_uow_probe (id, note) VALUES ({escapedRowId}, {"after-kill-first"})");
        await first.Should().ThrowAsync<Exception>(
            "the first command after the backend termination must fail");
        lease.IsReleased.Should().BeFalse("the lease is still owned by the not-yet-released session");
        lease.IsValid.Should().BeFalse(
            "the borrowed transaction died with the connection; the lease must reflect that liveness");

        var second = async () => await session.ExecuteAsync(
            $"INSERT INTO palorm_uow_probe (id, note) VALUES ({escapedRowId}, {"after-kill-second"})");
        var secondFailure = (await second.Should().ThrowAsync<Exception>(
            "a managed session must not silently reconnect and autocommit outside the borrowed transaction")).Which;
        secondFailure.Message.Should().Contain(
            "outside the intended transaction",
            "the borrowed transaction died with the connection; every further command must fail closed " +
            "instead of executing outside the UoW");

        var complete = async () => await unitOfWorkScope.CompleteAsync();
        await complete.Should().ThrowAsync<Exception>(
            "the settlement must not report success after the borrowed connection died");

        unitOfWorkScope.TransactionOutcome.Should().Be(
            UnitOfWorkTransactionOutcome.Unknown,
            "a dead managed session can never confirm any transaction outcome");
        unitOfWorkScope.State.Should().Be(UnitOfWorkState.Failed);

        CountRows(armedRowId).Should().Be(0, "the uncommitted armed insert must be discarded");
        CountRows(escapedRowId).Should().Be(
            0,
            "no write may escape the UoW transaction after the connection died (the P2 v1 defect)");
        unitOfWorkScope.RollbackTerminationFailure.Should().BeOfType<UnitOfWorkAbandonFailureException>(
            "the original termination failure must remain inspectable");
    }

    [Fact]
    public async Task Complete_after_a_caught_statement_error_reports_rollback_and_publishes_nothing()
    {
        var rowId = Guid.NewGuid();
        var entity = new ProbeEntity();
        entity.AddDomainEvent(new ProbeEvent("must-not-publish"));

        using var scope = _provider.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();

        await using var unitOfWorkScope = manager.BeginScope();
        await unitOfWorkScope.StartAsync();
        var session = GetSession<PostgreSqlProvider>(unitOfWorkScope);
        await session.ExecuteAsync($"INSERT INTO palorm_uow_probe (id, note) VALUES ({rowId}, {"first"})");

        var duplicateInsert = async () => await session.ExecuteAsync(
            $"INSERT INTO palorm_uow_probe (id, note) VALUES ({rowId}, {"duplicate"})");
        var violation = (await duplicateInsert.Should().ThrowAsync<PostgresException>()).Which;
        violation.SqlState.Should().Be("23505", "the caught statement error aborts the PostgreSQL transaction");

        ((PalOrmUnitOfWork<PostgreSqlProvider>)unitOfWorkScope.UnitOfWork).TrackEntity(entity);

        var complete = async () => await unitOfWorkScope.CompleteAsync();
        var flushFailure = (await complete.Should().ThrowAsync<PostgresException>()).Which;
        flushFailure.SqlState.Should().Be(
            "25P02",
            "the flush probe must surface the aborted transaction instead of letting COMMIT be silently downgraded to ROLLBACK");

        unitOfWorkScope.State.Should().Be(
            UnitOfWorkState.RolledBack,
            "the flush probe surfaced the aborted transaction and the rollback was confirmed");
        unitOfWorkScope.TransactionOutcome.Should().Be(
            UnitOfWorkTransactionOutcome.RolledBack,
            "a transaction discarded by PostgreSQL must be reported as rolled back, never as committed");
        unitOfWorkScope.NotificationOutcome.Should().Be(
            UnitOfWorkNotificationOutcome.None,
            "post-commit notifications never run after a failed flush");

        _publisher.Published.Should().BeEmpty("no domain event may be published for a discarded transaction");
        entity.DomainEvents.Should().HaveCount(1, "the unpublished event queue must not be cleared");
        CountRows(rowId).Should().Be(0, "PostgreSQL discarded the whole transaction");
    }

    [Fact]
    public async Task Dispose_during_begin_reclaims_the_connection_after_the_in_flight_operation_finishes()
    {
        GatedOpenProvider.Reset();
        var unitOfWork = new PalOrmUnitOfWork<GatedOpenProvider>(CreateOptions(), _publisher);

        var beginTask = unitOfWork.BeginTransactionAsync(new UnitOfWorkBeginOptions());
        await GatedOpenProvider.WaitUntilOpenEnteredAsync();

        unitOfWork.Dispose();
        unitOfWork.Session.Should().BeNull(
            "the release request cannot finish while begin owns the operation; cleanup stays deferred");

        GatedOpenProvider.Release();

        var begin = async () => await beginTask;
        await begin.Should().ThrowAsync<ObjectDisposedException>(
            "a begin coordinated with a pending dispose must fail deterministically, not expose a half-usable session");
        unitOfWork.Session.Should().BeNull("the coordinated cleanup must release the borrowed resources");

        await WaitForSessionConnectionsAsync(0, "the coordinated release must reclaim the physical connection");

        unitOfWork.Dispose();
        unitOfWork.Session.Should().BeNull("dispose stays idempotent after the deferred cleanup completed");
    }

    [Fact]
    public async Task Begin_observes_the_configured_connection_timeout_when_the_open_blocks()
    {
        GatedOpenProvider.Reset();
        var options = CreateOptions() with { ConnectionTimeout = TimeSpan.FromMilliseconds(200) };
        var unitOfWork = new PalOrmUnitOfWork<GatedOpenProvider>(options, _publisher);

        using var caller = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var stopwatch = Stopwatch.StartNew();
        var begin = async () => await unitOfWork.BeginTransactionAsync(new UnitOfWorkBeginOptions(), caller.Token);

        var thrown = (await begin.Should().ThrowAsync<TimeoutException>(
                "a blocked connection open must observe the configured DbOptions.ConnectionTimeout"))
            .Which;
        stopwatch.Stop();

        thrown.Message.Should().Contain("Connection open timed out after");
        caller.IsCancellationRequested.Should().BeFalse(
            "the configured connection budget must fire before the caller's own cancellation");
        stopwatch.Elapsed.Should().BeLessThan(
            TimeSpan.FromSeconds(5),
            "the configured 200 ms budget must bound the open instead of waiting for the caller token");
        unitOfWork.Session.Should().BeNull("a timed-out begin must not leave a half-open managed session");

        unitOfWork.Dispose();
    }

    [Fact]
    public async Task Begin_preserves_caller_cancellation_when_the_connection_budget_is_larger()
    {
        GatedOpenProvider.Reset();
        var options = CreateOptions() with { ConnectionTimeout = TimeSpan.FromSeconds(30) };
        var unitOfWork = new PalOrmUnitOfWork<GatedOpenProvider>(options, _publisher);

        using var caller = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        var stopwatch = Stopwatch.StartNew();
        var begin = async () => await unitOfWork.BeginTransactionAsync(new UnitOfWorkBeginOptions(), caller.Token);

        await begin.Should().ThrowAsync<OperationCanceledException>(
            "caller cancellation must propagate instead of being converted into a connection timeout");
        stopwatch.Stop();

        caller.IsCancellationRequested.Should().BeTrue();
        stopwatch.Elapsed.Should().BeLessThan(
            TimeSpan.FromSeconds(5),
            "the caller's 300 ms cancellation must not wait for the 30 s connection budget");
        unitOfWork.Session.Should().BeNull("a cancelled begin must not leave a half-open managed session");

        unitOfWork.Dispose();
    }

    [Fact]
    public async Task Commit_confirmed_cleanup_failure_preserves_committed_fact_without_a_second_write()
    {
        await using var provider = BuildProvider<CleanupFaultingProvider>();
        using var scope = provider.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
        var rowId = Guid.NewGuid();

        await using var unitOfWorkScope = manager.BeginScope();
        await unitOfWorkScope.StartAsync();
        await GetSession<CleanupFaultingProvider>(unitOfWorkScope).ExecuteAsync(
            $"INSERT INTO palorm_uow_probe (id, note) VALUES ({rowId}, {"cleanup-failure"})");

        var complete = async () => await unitOfWorkScope.CompleteAsync();
        await complete.Should().ThrowAsync<UnitOfWorkCommitCleanupFailureException>(
            "a confirmed commit followed by a resource release failure is a cleanup failure, not an unknown commit");

        unitOfWorkScope.State.Should().Be(UnitOfWorkState.Failed);
        unitOfWorkScope.TransactionOutcome.Should().Be(
            UnitOfWorkTransactionOutcome.Committed,
            "the confirmed commit must be preserved even when the subsequent cleanup fails");
        unitOfWorkScope.NotificationOutcome.Should().Be(
            UnitOfWorkNotificationOutcome.None,
            "post-commit notifications never run when the commit phase throws");

        CountRows(rowId).Should().Be(1, "the confirmed commit must be durable");
        CountRowsWithNote("cleanup-failure").Should().Be(
            1,
            "no second write may be attempted while settling the cleanup failure");
    }

    private static DataSession<TProvider> GetSession<TProvider>(IUnitOfWorkScope unitOfWorkScope)
        where TProvider : IDbProvider
        => ((PalOrmUnitOfWork<TProvider>)unitOfWorkScope.UnitOfWork).Session
            ?? throw new InvalidOperationException("The PalORM session must exist after StartAsync.");

    private async Task TerminateBackend(int backendPid)
    {
        await using var connection = new NpgsqlConnection(_postgres);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT pg_terminate_backend(@pid)";
        command.Parameters.AddWithValue("pid", backendPid);
        await command.ExecuteScalarAsync();
    }

    private async Task WaitForSessionConnectionsAsync(int expected, string? because = null)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (true)
        {
            var actual = CountSessionConnections();
            if (actual == expected)
            {
                return;
            }

            if (DateTime.UtcNow >= deadline)
            {
                actual.Should().Be(expected, because);
                return;
            }

            await Task.Delay(25);
        }
    }

    private int CountSessionConnections()
    {
        using var connection = new NpgsqlConnection(_postgres);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT COUNT(*) FROM pg_stat_activity WHERE application_name = 'crest-palorm-uow-probe'";
        return Convert.ToInt32(command.ExecuteScalar());
    }

    private int CountRows(Guid rowId)
    {
        using var connection = new NpgsqlConnection(_postgres);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"""SELECT COUNT(*) FROM "{_schemaName}".palorm_uow_probe WHERE id = @id""";
        command.Parameters.AddWithValue("id", rowId);
        return Convert.ToInt32(command.ExecuteScalar());
    }

    private int CountRowsWithNote(string note)
    {
        using var connection = new NpgsqlConnection(_postgres);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"""SELECT COUNT(*) FROM "{_schemaName}".palorm_uow_probe WHERE note = @note""";
        command.Parameters.AddWithValue("note", note);
        return Convert.ToInt32(command.ExecuteScalar());
    }

    private sealed class ProbeEntity : Entity<Guid>
    {
        public ProbeEntity()
        {
            Id = Guid.NewGuid();
        }
    }

    private sealed class ProbeEvent : DomainEvent
    {
        public ProbeEvent(string name)
        {
            Name = name;
        }

        public string Name { get; }
    }

    private sealed class RecordingDomainEventPublisher : IDomainEventPublisher
    {
        public List<string> Published { get; } = new();

        public Task PublishAsync(IDomainEvent domainEvent, CancellationToken cancellationToken = default)
        {
            Published.Add(((ProbeEvent)domainEvent).Name);
            return Task.CompletedTask;
        }

        public Task PublishAsync<TEvent>(TEvent domainEvent, CancellationToken cancellationToken = default)
            where TEvent : IDomainEvent
            => PublishAsync((IDomainEvent)domainEvent, cancellationToken);
    }

    /// <summary>测试 Provider：连接打开前等待显式放行，用于确定性制造 begin 与 Dispose 的并发窗口。</summary>
    private sealed class GatedOpenProvider : IDbProvider
    {
        private static TaskCompletionSource _openGate = CreateSignal();
        private static TaskCompletionSource _openEntered = CreateSignal();

        public static string Name => PostgreSqlProvider.Name;

        public static SqlDialect Dialect => PostgreSqlProvider.Dialect;

        public static DbConnection CreateConnection(string connectionString, DbOptions options)
            => new GatedConnection(new NpgsqlConnection(connectionString));

        public static string QuoteIdentifier(string identifier) => PostgreSqlProvider.QuoteIdentifier(identifier);

        public static string QuoteQualifiedIdentifier(string? schema, string identifier)
            => PostgreSqlProvider.QuoteQualifiedIdentifier(schema, identifier);

        public static bool SupportsReturningClause => PostgreSqlProvider.SupportsReturningClause;

        public static string CurrentTimestampExpression => PostgreSqlProvider.CurrentTimestampExpression;

        public static DbParameter CreateParameter(string name, object? value)
            => PostgreSqlProvider.CreateParameter(name, value);

        public static void NormalizeCommandParameters(DbCommand command)
            => PostgreSqlProvider.NormalizeCommandParameters(command);

        public static void NormalizeBatchCommandParameters(DbBatchCommand command)
            => PostgreSqlProvider.NormalizeBatchCommandParameters(command);

        public static bool IsConnectionFailure(Exception exception) => PostgreSqlProvider.IsConnectionFailure(exception);

        public static bool IsUniqueViolation(Exception exception) => PostgreSqlProvider.IsUniqueViolation(exception);

        public static int ConfigureSchemaCommand(DbCommand command, string tableName, string? schema = null)
            => PostgreSqlProvider.ConfigureSchemaCommand(command, tableName, schema);

        public static void Reset()
        {
            _openGate = CreateSignal();
            _openEntered = CreateSignal();
        }

        public static Task WaitUntilOpenEnteredAsync()
            => _openEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));

        public static void Release() => _openGate.TrySetResult();

        private static TaskCompletionSource CreateSignal()
            => new(TaskCreationOptions.RunContinuationsAsynchronously);

        private sealed class GatedConnection : DbConnection
        {
            private readonly NpgsqlConnection _inner;

            public GatedConnection(NpgsqlConnection inner)
            {
                _inner = inner;
            }

            [System.Diagnostics.CodeAnalysis.AllowNull]
            public override string ConnectionString
            {
                get => _inner.ConnectionString;
                set => _inner.ConnectionString = value;
            }

            public override string Database => _inner.Database;

            public override string DataSource => _inner.DataSource;

            public override string ServerVersion => _inner.ServerVersion;

            public override ConnectionState State => _inner.State;

            public override async Task OpenAsync(CancellationToken cancellationToken)
            {
                _openEntered.TrySetResult();
                await _openGate.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
                await _inner.OpenAsync(cancellationToken).ConfigureAwait(false);
            }

            public override void ChangeDatabase(string databaseName) => _inner.ChangeDatabase(databaseName);

            public override void Close() => _inner.Close();

            public override void Open() => _inner.Open();

            protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel)
                => _inner.BeginTransaction(isolationLevel);

            protected override DbCommand CreateDbCommand() => _inner.CreateCommand();

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    _inner.Dispose();
                }

                base.Dispose(disposing);
            }

            public override ValueTask DisposeAsync() => _inner.DisposeAsync();
        }
    }

    /// <summary>测试 Provider：连接释放注入确定性失败，用于制造「提交已确认、随后清理失败」的结算路径。</summary>
    private sealed class CleanupFaultingProvider : IDbProvider
    {
        public static string Name => PostgreSqlProvider.Name;

        public static SqlDialect Dialect => PostgreSqlProvider.Dialect;

        public static DbConnection CreateConnection(string connectionString, DbOptions options)
            => new DisposeFaultingConnection(new NpgsqlConnection(connectionString));

        public static string QuoteIdentifier(string identifier) => PostgreSqlProvider.QuoteIdentifier(identifier);

        public static string QuoteQualifiedIdentifier(string? schema, string identifier)
            => PostgreSqlProvider.QuoteQualifiedIdentifier(schema, identifier);

        public static bool SupportsReturningClause => PostgreSqlProvider.SupportsReturningClause;

        public static string CurrentTimestampExpression => PostgreSqlProvider.CurrentTimestampExpression;

        public static DbParameter CreateParameter(string name, object? value)
            => PostgreSqlProvider.CreateParameter(name, value);

        public static void NormalizeCommandParameters(DbCommand command)
            => PostgreSqlProvider.NormalizeCommandParameters(command);

        public static void NormalizeBatchCommandParameters(DbBatchCommand command)
            => PostgreSqlProvider.NormalizeBatchCommandParameters(command);

        public static bool IsConnectionFailure(Exception exception) => PostgreSqlProvider.IsConnectionFailure(exception);

        public static bool IsUniqueViolation(Exception exception) => PostgreSqlProvider.IsUniqueViolation(exception);

        public static int ConfigureSchemaCommand(DbCommand command, string tableName, string? schema = null)
            => PostgreSqlProvider.ConfigureSchemaCommand(command, tableName, schema);

        private sealed class DisposeFaultingConnection : DbConnection
        {
            private readonly NpgsqlConnection _inner;
            private int _disposed;

            public DisposeFaultingConnection(NpgsqlConnection inner)
            {
                _inner = inner;
            }

            [System.Diagnostics.CodeAnalysis.AllowNull]
            public override string ConnectionString
            {
                get => _inner.ConnectionString;
                set => _inner.ConnectionString = value;
            }

            public override string Database => _inner.Database;

            public override string DataSource => _inner.DataSource;

            public override string ServerVersion => _inner.ServerVersion;

            public override ConnectionState State => _inner.State;

            public override Task OpenAsync(CancellationToken cancellationToken)
                => _inner.OpenAsync(cancellationToken);

            public override void ChangeDatabase(string databaseName) => _inner.ChangeDatabase(databaseName);

            public override void Close() => _inner.Close();

            public override void Open() => _inner.Open();

            protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel)
                => _inner.BeginTransaction(isolationLevel);

            protected override DbCommand CreateDbCommand() => _inner.CreateCommand();

            protected override void Dispose(bool disposing)
            {
                if (disposing && Interlocked.Exchange(ref _disposed, 1) == 0)
                {
                    _inner.Dispose();
                    throw new IOException(
                        "Injected cleanup failure: the connection release fails after the commit was confirmed.");
                }

                base.Dispose(disposing);
            }

            public override async ValueTask DisposeAsync()
            {
                if (Interlocked.Exchange(ref _disposed, 1) == 0)
                {
                    await _inner.DisposeAsync().ConfigureAwait(false);
                    throw new IOException(
                        "Injected cleanup failure: the connection release fails after the commit was confirmed.");
                }
            }
        }
    }
}
