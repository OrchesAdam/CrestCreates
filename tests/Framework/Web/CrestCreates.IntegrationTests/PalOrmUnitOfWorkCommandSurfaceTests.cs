using System;
using System.Data;
using System.Data.Common;
using System.Runtime.CompilerServices;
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
/// PalORM 受限命令面真实 PostgreSQL 验收（Issue #197 P2 / G2 R2–R3 修订）：
/// 业务只能经受限命令面参与受管事务；事务控制命令与无法与 PostgreSQL 词法对齐的字符串形状
/// （E'...' 转义字符串等）被确定性拒绝，提前提交尝试后回滚必须零落库；
/// 公开受管事务句柄是不透明身份，任何公开入口都拿不到可提交的原生事务。
/// 使用专属实例（CREST_PALORM_TEST_PG_CONNECTION），独立 schema 隔离。
/// </summary>
public sealed class PalOrmUnitOfWorkCommandSurfaceTests : IAsyncLifetime
{
    private readonly string _postgres = ExternalTestServices.RequiredConnectionString(
        "CREST_PALORM_TEST_PG_CONNECTION", "PostgreSQL 16");

    private readonly string _schemaName = $"palormcmd_{Guid.NewGuid():N}";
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
    public async Task Business_entry_rejects_transaction_control_and_rollback_lands_nothing()
    {
        var rowId = Guid.NewGuid();

        using (var scope = _provider.CreateScope())
        {
            var manager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();

            await using (var unitOfWorkScope = manager.BeginScope())
            {
                await unitOfWorkScope.StartAsync();

                var unitOfWork = (PalOrmUnitOfWork<PostgreSqlProvider>)unitOfWorkScope.UnitOfWork;
                var commands = unitOfWorkScope.UnitOfWork
                    .Should().BeAssignableTo<IPalOrmUnitOfWorkCommands>().Subject;

                var managed = (IUnitOfWorkManagedResource)unitOfWork;
                managed.ManagedResourceContext.Should().NotBeNull(
                    "the logical resource identity must exist while the transaction is active")
                    .And.NotBeSameAs(
                        unitOfWork.Session,
                        "the resource identity is a reference marker, never the operable managed session");

                var transactionHandle = managed.ManagedTransactionHandle;
                transactionHandle.Should().NotBeNull(
                        "the managed transaction identity must exist while the transaction is active")
                    .And.NotBeAssignableTo<DbTransaction>(
                        "the public handle must be a non-operable identity marker, never the committable native transaction")
                    .And.NotBeAssignableTo<DbConnection>(
                        "the public handle must never expose the underlying connection");

                UnitOfWorkExecutionContext.TryGetCurrentManagedTransaction(null, out var ambientHandle, out _, out _)
                    .Should().BeTrue("the ambient admission must see the started managed transaction");
                ambientHandle.Should().BeSameAs(
                    transactionHandle,
                    "both public entry points must expose the same non-operable identity marker");

                (await commands.ExecuteAsync(
                        $"INSERT INTO palorm_uow_probe (id, note) VALUES ({rowId}, {"early-commit-probe"})"))
                    .Should().Be(1);

                CountRows(rowId).Should().Be(
                    0,
                    "writes stay inside the unit-of-work transaction until the unit of work completes");

                FormattableString[] controlStatements =
                {
                    $"COMMIT",
                    $"END",
                    $"ROLLBACK",
                    $"SAVEPOINT s1",
                    $"RELEASE SAVEPOINT s1",
                    $"SET TRANSACTION READ ONLY",
                    $"SELECT 1; COMMIT"
                };

                foreach (var statement in controlStatements)
                {
                    var attempt = async () => await commands.ExecuteAsync(statement);
                    await attempt.Should().ThrowAsync<InvalidOperationException>(
                            "transaction control must stay inside the unit-of-work ownership boundary")
                        .WithMessage("*transaction control*");
                }

                FormattableString[] unverifiableLiterals =
                {
                    // R3 探针原形：E'\'' 在 PostgreSQL 中是「一个转义引号」，随后的 COMMIT 是真实语句；
                    // 普通扫法会把整段当作未闭合字符串而漏检——受限面必须拒收该形状。
                    FormattableStringFactory.Create("""SELECT E'\''; COMMIT"""),
                    FormattableStringFactory.Create("SELECT 'a\\''; COMMIT"),
                    FormattableStringFactory.Create("SELECT U&'d\\0061t\\+000061'; COMMIT")
                };

                foreach (var literal in unverifiableLiterals)
                {
                    var attempt = async () => await commands.ExecuteAsync(literal);
                    await attempt.Should().ThrowAsync<InvalidOperationException>(
                            "string shapes the guard cannot align with PostgreSQL statement boundaries " +
                            "(escape strings, unicode escapes, ambiguous backslashes) must be rejected")
                        .WithMessage("*restricted PalORM unit-of-work command surface*");
                }

                CountRows(rowId).Should().Be(
                    0,
                    "no attempted early commit, including escaped-string smuggling, may land outside the unit of work");

                (await commands.ScalarAsync<int>(
                        $"SELECT count(*)::int FROM palorm_uow_probe WHERE id = {rowId}"))
                    .Should().Be(
                        1,
                        "rejecting transaction control must not damage the still-active unit-of-work transaction");

                await unitOfWorkScope.RollbackAsync();

                unitOfWorkScope.State.Should().Be(UnitOfWorkState.RolledBack);
                unitOfWorkScope.TransactionOutcome.Should().Be(UnitOfWorkTransactionOutcome.RolledBack);
            }
        }

        CountRows(rowId).Should().Be(
            0,
            "an attempted early commit must never escape the unit-of-work transaction");
    }

    [Fact]
    public async Task Commands_require_an_active_unit_of_work()
    {
        using var scope = _provider.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();

        await using var unitOfWorkScope = manager.BeginScope();
        var commands = unitOfWorkScope.UnitOfWork
            .Should().BeAssignableTo<IPalOrmUnitOfWorkCommands>().Subject;

        var execute = async () => await commands.ExecuteAsync($"SELECT 1");

        await execute.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*no active managed transaction*");
    }

    [Fact]
    public async Task Participant_cannot_settle_the_owner_transaction_and_owner_rollback_lands_nothing()
    {
        var rowId = Guid.NewGuid();

        using var scope = _provider.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();

        await using var ownerScope = manager.BeginScope();
        await ownerScope.StartAsync();

        await using var participantScope = manager.BeginScope();
        participantScope.IsOwner.Should().BeFalse("a nested Required scope joins the active owner");
        participantScope.UnitOfWork.Should().BeSameAs(
            ownerScope.UnitOfWork, "the kernel hands participants the very same provider instance");
        await participantScope.StartAsync();

        var commands = participantScope.UnitOfWork
            .Should().BeAssignableTo<IPalOrmUnitOfWorkCommands>().Subject;
        (await commands.ExecuteAsync(
                $"INSERT INTO palorm_uow_probe (id, note) VALUES ({rowId}, {"participant-write"})"))
            .Should().Be(1);
        CountRows(rowId).Should().Be(0, "the participant write stays inside the owner transaction");

        var participantCommit = async () => await participantScope.UnitOfWork.CommitTransactionAsync();
        await participantCommit.Should().ThrowAsync<InvalidOperationException>(
                "only the frame that started the transaction may settle it; " +
                "a joined participant must not commit the owner's transaction")
            .WithMessage("*owner*");

        var participantRollback = async () => await participantScope.UnitOfWork.RollbackTransactionAsync();
        await participantRollback.Should().ThrowAsync<InvalidOperationException>(
                "participants must not settle the owner's transaction either")
            .WithMessage("*owner*");

        CountRows(rowId).Should().Be(0, "no participant settlement attempt may land outside the unit of work");

        await participantScope.CompleteAsync();
        await ownerScope.RollbackAsync();

        ownerScope.State.Should().Be(UnitOfWorkState.RolledBack);
        ownerScope.TransactionOutcome.Should().Be(UnitOfWorkTransactionOutcome.RolledBack);
        CountRows(rowId).Should().Be(0, "the owner rollback must land nothing");
    }

    [Fact]
    public async Task Execute_runs_the_validated_snapshot_not_a_mutated_second_read()
    {
        var rowId = Guid.NewGuid();

        using var scope = _provider.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();

        await using var unitOfWorkScope = manager.BeginScope();
        await unitOfWorkScope.StartAsync();
        var commands = unitOfWorkScope.UnitOfWork
            .Should().BeAssignableTo<IPalOrmUnitOfWorkCommands>().Subject;

        FormattableString safe = $"INSERT INTO palorm_uow_probe (id, note) VALUES ({rowId}, {"snapshot-safe"})";
        var evil = FormattableStringFactory.Create(
            "INSERT INTO palorm_uow_probe (id, note) VALUES ({0}, {1}); COMMIT", rowId, "mutated-evil");
        var command = new MutatingFormattableString(safe, evil);

        (await commands.ExecuteAsync(command)).Should().Be(1);

        CountRows(rowId).Should().Be(
            0,
            "the mutated second text (an early COMMIT) must never execute; " +
            "the write stays inside the unit-of-work transaction");
        (await commands.ScalarAsync<string>(
                $"SELECT note FROM palorm_uow_probe WHERE id = {rowId}"))
            .Should().Be("snapshot-safe", "the validated first text is the statement that executes");

        await unitOfWorkScope.RollbackAsync();
        CountRows(rowId).Should().Be(0);
    }

    [Fact]
    public async Task Scalar_runs_the_validated_snapshot_not_a_mutated_second_read()
    {
        var rowId = Guid.NewGuid();

        using var scope = _provider.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();

        await using var unitOfWorkScope = manager.BeginScope();
        await unitOfWorkScope.StartAsync();
        var commands = unitOfWorkScope.UnitOfWork
            .Should().BeAssignableTo<IPalOrmUnitOfWorkCommands>().Subject;

        (await commands.ExecuteAsync(
                $"INSERT INTO palorm_uow_probe (id, note) VALUES ({rowId}, {"scalar-snapshot"})"))
            .Should().Be(1);

        var command = new MutatingFormattableString(
            (FormattableString)$"SELECT 1", (FormattableString)$"SELECT 1; COMMIT");
        (await commands.ScalarAsync<int>(command)).Should().Be(1);

        CountRows(rowId).Should().Be(
            0,
            "the mutated second text (an early COMMIT) must never execute; " +
            "the transaction must still hold the pending insert");

        await unitOfWorkScope.RollbackAsync();
        CountRows(rowId).Should().Be(0);
    }

    private sealed class MutatingFormattableString : FormattableString
    {
        private readonly FormattableString _first;
        private readonly FormattableString _second;
        private int _formatReads;

        public MutatingFormattableString(FormattableString first, FormattableString second)
        {
            _first = first;
            _second = second;
        }

        public override string Format
            => Interlocked.Increment(ref _formatReads) == 1 ? _first.Format : _second.Format;

        public override int ArgumentCount => _first.ArgumentCount;

        public override object? GetArgument(int index) => _first.GetArgument(index);

        public override object?[] GetArguments() => _first.GetArguments();

        public override string ToString(IFormatProvider? formatProvider)
            => string.Format(formatProvider, Format, GetArguments());
    }

    private int CountRows(Guid rowId)
    {
        using var connection = new NpgsqlConnection(_postgres);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            $"SELECT COUNT(*) FROM \"{_schemaName}\".palorm_uow_probe WHERE id = @id";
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
