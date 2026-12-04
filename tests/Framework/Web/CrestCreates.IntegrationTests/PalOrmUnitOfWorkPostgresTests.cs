using System;
using System.Data;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Data.Abstractions;
using CrestCreates.Data.PalORM.Extensions;
using CrestCreates.Data.PalORM.UnitOfWork;
using CrestCreates.Domain.DomainEvents;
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
/// PalORM UoW Provider 真实 PostgreSQL 契约（Issue #197 P2 / G2 门禁）：
/// 提交持久、回滚丢弃、隔离级别实测、join 单事务语义与连接级故障后的结果分类。
/// 使用专属实例（CREST_PALORM_TEST_PG_CONNECTION，见 infra/README.md），独立 schema 隔离。
/// </summary>
public sealed class PalOrmUnitOfWorkPostgresTests : IAsyncLifetime
{
    private readonly string _postgres = ExternalTestServices.RequiredConnectionString(
        "CREST_PALORM_TEST_PG_CONNECTION", "PostgreSQL 16");

    private readonly string _schemaName = $"paluow_{Guid.NewGuid():N}";
    private ServiceProvider _provider = null!;

    private string ConnectionString =>
        $"{_postgres};Search Path={_schemaName};Application Name=crest-palorm-uow-probe;Pooling=false";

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

        var services = new ServiceCollection();
        services.AddSingleton<IDomainEventPublisher>(new NoOpDomainEventPublisher());
        services.AddUnitOfWork();
        services.AddPalOrmUnitOfWork<PostgreSqlProvider>(
            _ => new DbOptions
            {
                ConnectionString = ConnectionString,
                ConnectionTimeout = TimeSpan.FromSeconds(5),
                CommandTimeout = TimeSpan.FromSeconds(5),
                MaxRetries = 0,
                CircuitBreakerThreshold = 0
            },
            new UnitOfWorkProviderCapabilities
            {
                SupportedIsolationLevels = new[]
                {
                    IsolationLevel.ReadCommitted,
                    IsolationLevel.RepeatableRead,
                    IsolationLevel.Serializable
                }
            });

        _provider = services.BuildServiceProvider();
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

    [Fact]
    public async Task Commit_persists_writes_and_reports_committed()
    {
        var rowId = Guid.NewGuid();

        using (var scope = _provider.CreateScope())
        {
            var manager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();

            await using (var unitOfWorkScope = manager.BeginScope())
            {
                await unitOfWorkScope.StartAsync();
                var affected = await GetSession(unitOfWorkScope)
                    .ExecuteAsync($"INSERT INTO palorm_uow_probe (id, note) VALUES ({rowId}, {"committed"})");
                affected.Should().Be(1);

                await unitOfWorkScope.CompleteAsync();

                unitOfWorkScope.State.Should().Be(UnitOfWorkState.Completed);
                unitOfWorkScope.TransactionOutcome.Should().Be(UnitOfWorkTransactionOutcome.Committed);
                unitOfWorkScope.NotificationOutcome.Should().Be(UnitOfWorkNotificationOutcome.Succeeded);
            }
        }

        CountRows(rowId).Should().Be(1, "the confirmed commit must be durable");
    }

    [Fact]
    public async Task Rollback_discards_writes_and_reports_rolled_back()
    {
        var rowId = Guid.NewGuid();

        using (var scope = _provider.CreateScope())
        {
            var manager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();

            await using (var unitOfWorkScope = manager.BeginScope())
            {
                await unitOfWorkScope.StartAsync();
                await GetSession(unitOfWorkScope)
                    .ExecuteAsync($"INSERT INTO palorm_uow_probe (id, note) VALUES ({rowId}, {"rolled-back"})");

                await unitOfWorkScope.RollbackAsync();

                unitOfWorkScope.State.Should().Be(UnitOfWorkState.RolledBack);
                unitOfWorkScope.TransactionOutcome.Should().Be(UnitOfWorkTransactionOutcome.RolledBack);
            }
        }

        CountRows(rowId).Should().Be(0, "an explicitly rolled back write must not be visible");
    }

    [Theory]
    [InlineData(IsolationLevel.ReadCommitted, "read committed")]
    [InlineData(IsolationLevel.RepeatableRead, "repeatable read")]
    [InlineData(IsolationLevel.Serializable, "serializable")]
    public async Task Declared_isolation_levels_reach_the_actual_transaction(IsolationLevel isolationLevel, string expected)
    {
        using var scope = _provider.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();

        await using var unitOfWorkScope = manager.BeginScope(new UnitOfWorkOptions
        {
            IsolationLevel = isolationLevel
        });

        await unitOfWorkScope.StartAsync();

        var actual = await GetSession(unitOfWorkScope).ScalarAsync<string>($"SHOW transaction_isolation");
        actual.Should().Be(expected, "the declared isolation level must reach the actual database transaction");

        await unitOfWorkScope.CompleteAsync();
        unitOfWorkScope.TransactionOutcome.Should().Be(UnitOfWorkTransactionOutcome.Committed);
    }

    [Fact]
    public async Task Join_participant_completes_inside_the_owner_transaction()
    {
        var ownerRowId = Guid.NewGuid();
        var joinRowId = Guid.NewGuid();

        using (var scope = _provider.CreateScope())
        {
            var manager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();

            await using (var owner = manager.BeginScope())
            {
                await owner.StartAsync();
                await GetSession(owner)
                    .ExecuteAsync($"INSERT INTO palorm_uow_probe (id, note) VALUES ({ownerRowId}, {"owner"})");

                await using (var join = manager.BeginScope())
                {
                    join.IsOwner.Should().BeFalse();
                    join.UnitOfWork.Should().BeSameAs(owner.UnitOfWork, "a join must reuse the owner's unit of work");

                    await join.StartAsync();
                    await GetSession(join)
                        .ExecuteAsync($"INSERT INTO palorm_uow_probe (id, note) VALUES ({joinRowId}, {"join"})");

                    await join.CompleteAsync();

                    join.State.Should().Be(UnitOfWorkState.Completed);
                    owner.TransactionOutcome.Should().Be(
                        UnitOfWorkTransactionOutcome.NotStarted,
                        "participant completion must not commit the owner's transaction");
                }

                await owner.CompleteAsync();
                owner.TransactionOutcome.Should().Be(UnitOfWorkTransactionOutcome.Committed);
            }
        }

        CountRows(ownerRowId).Should().Be(1);
        CountRows(joinRowId).Should().Be(1, "participant writes commit with the single owner transaction");
    }

    [Fact]
    public async Task Join_rollback_marks_the_owner_rollback_only_and_discards_all_writes()
    {
        var ownerRowId = Guid.NewGuid();
        var joinRowId = Guid.NewGuid();

        using (var scope = _provider.CreateScope())
        {
            var manager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();

            await using (var owner = manager.BeginScope())
            {
                await owner.StartAsync();
                await GetSession(owner)
                    .ExecuteAsync($"INSERT INTO palorm_uow_probe (id, note) VALUES ({ownerRowId}, {"owner"})");

                await using (var join = manager.BeginScope())
                {
                    await join.StartAsync();
                    await GetSession(join)
                        .ExecuteAsync($"INSERT INTO palorm_uow_probe (id, note) VALUES ({joinRowId}, {"join"})");

                    await join.RollbackAsync();
                }

                var act = async () => await owner.CompleteAsync();

                await act.Should().ThrowAsync<UnitOfWorkRollbackOnlyException>();
                owner.TransactionOutcome.Should().Be(UnitOfWorkTransactionOutcome.RolledBack);
            }
        }

        CountRows(ownerRowId).Should().Be(0, "a rollback-only owner must not commit any participant's writes");
        CountRows(joinRowId).Should().Be(0);
    }

    [Fact]
    public async Task Begin_with_cancelled_token_fails_without_leaving_a_managed_session()
    {
        using var scope = _provider.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();

        await using var unitOfWorkScope = manager.BeginScope();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var act = async () => await unitOfWorkScope.StartAsync(cancellation.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        ((PalOrmUnitOfWork<PostgreSqlProvider>)unitOfWorkScope.UnitOfWork).Session.Should().BeNull(
            "a cancelled start must not leave a half-open managed session");
    }

    [Fact]
    public async Task Managed_session_connections_are_released_after_commit_and_rollback()
    {
        using var scope = _provider.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();

        await using (var committed = manager.BeginScope())
        {
            await committed.StartAsync();
            await WaitForSessionConnectionsAsync(1, "the managed session owns exactly one connection while active");
            await committed.CompleteAsync();
        }

        await WaitForSessionConnectionsAsync(0, "the committed session connection must be released");

        await using (var rolledBack = manager.BeginScope())
        {
            await rolledBack.StartAsync();
            await WaitForSessionConnectionsAsync(1);
            await rolledBack.RollbackAsync();
        }

        await WaitForSessionConnectionsAsync(0, "the rolled back session connection must be released");
    }

    [Fact]
    public async Task Failed_statement_inside_the_transaction_rolls_back_with_the_scope()
    {
        var rowId = Guid.NewGuid();

        using (var scope = _provider.CreateScope())
        {
            var manager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();

            await using (var unitOfWorkScope = manager.BeginScope())
            {
                await unitOfWorkScope.StartAsync();
                var session = GetSession(unitOfWorkScope);
                await session.ExecuteAsync($"INSERT INTO palorm_uow_probe (id, note) VALUES ({rowId}, {"first"})");

                var duplicateInsert = async () => await session.ExecuteAsync(
                    $"INSERT INTO palorm_uow_probe (id, note) VALUES ({rowId}, {"duplicate"})");
                var violation = (await duplicateInsert.Should().ThrowAsync<PostgresException>()).Which;
                violation.SqlState.Should().Be(
                    "23505",
                    "PalORM surfaces raw-SQL command failures as driver exceptions without translation");

                await unitOfWorkScope.RollbackAsync();
                unitOfWorkScope.TransactionOutcome.Should().Be(UnitOfWorkTransactionOutcome.RolledBack);
            }
        }

        CountRows(rowId).Should().Be(0, "an aborted transaction must not leave the first insert behind");
    }

    [Fact]
    public async Task Uncommitted_dispose_after_backend_termination_reports_unknown_not_rolled_back()
    {
        using (var scope = _provider.CreateScope())
        {
            var manager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();

            var unitOfWorkScope = manager.BeginScope();
            await unitOfWorkScope.StartAsync();
            var session = GetSession(unitOfWorkScope);
            await session.ExecuteAsync(
                $"INSERT INTO palorm_uow_probe (id, note) VALUES ({Guid.NewGuid()}, {"killed"})");

            var backendPid = await session.ScalarAsync<int>($"SELECT pg_backend_pid()");
            await TerminateBackend(backendPid);

            var act = () => unitOfWorkScope.Dispose();

            act.Should().Throw<UnitOfWorkCleanupException>(
                "a release that cannot confirm termination must not be silent");
            unitOfWorkScope.State.Should().Be(
                UnitOfWorkState.Failed,
                "the terminal rollback cannot be confirmed after the backend was terminated");
            unitOfWorkScope.TransactionOutcome.Should().Be(
                UnitOfWorkTransactionOutcome.Unknown,
                "an unconfirmed termination must never be reported as rolled back");
            unitOfWorkScope.RollbackTerminationFailure.Should().BeOfType<UnitOfWorkAbandonFailureException>(
                "the original termination failure must remain inspectable");
        }
    }

    [Fact]
    public async Task Commit_after_backend_termination_reports_unknown_instead_of_committed_or_rolled_back()
    {
        var rowId = Guid.NewGuid();

        using (var scope = _provider.CreateScope())
        {
            var manager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();

            await using (var unitOfWorkScope = manager.BeginScope())
            {
                await unitOfWorkScope.StartAsync();
                var session = GetSession(unitOfWorkScope);
                await session.ExecuteAsync($"INSERT INTO palorm_uow_probe (id, note) VALUES ({rowId}, {"terminated"})");

                var backendPid = await session.ScalarAsync<int>($"SELECT pg_backend_pid()");
                await TerminateBackend(backendPid);

                var act = async () => await unitOfWorkScope.CompleteAsync();

                await act.Should().ThrowAsync<Exception>(
                    "the commit dispatch fails once the backed session is terminated");
                unitOfWorkScope.TransactionOutcome.Should().Be(
                    UnitOfWorkTransactionOutcome.Unknown,
                    "a failed commit dispatch must never be reported as committed or rolled back");
                unitOfWorkScope.State.Should().Be(UnitOfWorkState.Failed);
            }
        }

        CountRows(rowId).Should().Be(0, "the terminated session's transaction was discarded by the server");
    }

    [Fact]
    public async Task Uncompleted_dispose_terminates_the_transaction_and_reports_rolled_back()
    {
        var rowId = Guid.NewGuid();

        using (var scope = _provider.CreateScope())
        {
            var manager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();

            var unitOfWorkScope = manager.BeginScope();
            await unitOfWorkScope.StartAsync();
            await GetSession(unitOfWorkScope)
                .ExecuteAsync($"INSERT INTO palorm_uow_probe (id, note) VALUES ({rowId}, {"abandoned"})");

            unitOfWorkScope.Dispose();

            unitOfWorkScope.State.Should().Be(UnitOfWorkState.RolledBack);
            unitOfWorkScope.TransactionOutcome.Should().Be(UnitOfWorkTransactionOutcome.RolledBack);
        }

        CountRows(rowId).Should().Be(0, "an uncompleted scope must terminate and discard its uncommitted writes");
    }

    private static DataSession<PostgreSqlProvider> GetSession(IUnitOfWorkScope unitOfWorkScope)
        => ((PalOrmUnitOfWork<PostgreSqlProvider>)unitOfWorkScope.UnitOfWork).Session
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
        command.CommandText =
            $"""SELECT COUNT(*) FROM "{_schemaName}".palorm_uow_probe WHERE id = @id""";
        command.Parameters.AddWithValue("id", rowId);
        return Convert.ToInt32(command.ExecuteScalar());
    }

    private sealed class NoOpDomainEventPublisher : IDomainEventPublisher
    {
        public Task PublishAsync(IDomainEvent domainEvent, CancellationToken cancellationToken = default)
            => Task.CompletedTask;

        public Task PublishAsync<TEvent>(TEvent domainEvent, CancellationToken cancellationToken = default)
            where TEvent : IDomainEvent
            => Task.CompletedTask;
    }
}
