using System;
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

namespace CrestCreates.IntegrationTests.PalOrm;

/// <summary>
/// P3 write-guard seam 探针（S2 RED 证据 → crest.3 转绿）：crest.2 的
/// <c>UpdateAsync(entity)</c> / <c>DeleteAsync(key)</c> 生成的 WHERE 只含主键
/// （+注解版本/租户后缀），无法附加调用方归属/软删/字符串戳谓词——同租户越权按键写会被
/// 无条件执行（S2 已锁定该缺口）。crest.3 的 guard 重载允许把谓词并入最终写命令；
/// 本探针现锁定其 fail-closed 行为：守卫失配 0 行且数据库零变更，守卫命中 1 行。
/// </summary>
public sealed class PalOrmWriteGuardSeamProbeTests : IAsyncLifetime
{
    private readonly string _postgres = ExternalTestServices.RequiredConnectionString(
        "CREST_PALORM_TEST_PG_CONNECTION", "PostgreSQL 16");

    private readonly string _schemaName = $"palguard_{Guid.NewGuid():N}";
    private ServiceProvider _provider = null!;

    private string ConnectionString =>
        $"{_postgres};Search Path={_schemaName};Application Name=crest-palorm-guard-probe;Pooling=false";

    public async Task InitializeAsync()
    {
        await using (var connection = new NpgsqlConnection(_postgres))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = PalOrmProbeSchema.CreateSql(_schemaName);
            await command.ExecuteNonQueryAsync();
        }

        var services = new ServiceCollection();
        services.AddSingleton<IDomainEventPublisher>(new NoOpDomainEventPublisher());
        services.AddUnitOfWork();
        services.AddPalOrmUnitOfWork<PostgreSqlProvider>(_ => new DbOptions
        {
            ConnectionString = ConnectionString,
            ConnectionTimeout = TimeSpan.FromSeconds(5),
            CommandTimeout = TimeSpan.FromSeconds(5),
            MaxRetries = 0,
            CircuitBreakerThreshold = 0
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
    public async Task Registry_probe_reads_seeded_row_through_generated_registration()
    {
        var rowId = Guid.NewGuid();
        SeedDoc(rowId, tenantId: "tenant-a", creatorId: Guid.NewGuid(), name: "seed");

        using var scope = _provider.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
        await using var unitOfWorkScope = manager.BeginScope();
        await unitOfWorkScope.StartAsync();

        var rows = await GetSession(unitOfWorkScope).From<PalOrmProbeDoc>().ToListAsync();
        rows.Should().ContainSingle(r => r.Id == rowId && r.Name == "seed");

        await unitOfWorkScope.CompleteAsync();
    }

    [Fact]
    public async Task Guard_probe_update_with_mismatched_ownership_affects_zero_rows_and_keeps_row()
    {
        var rowId = Guid.NewGuid();
        var ownerCreator = Guid.NewGuid();
        var currentUser = Guid.NewGuid();
        SeedDoc(rowId, tenantId: "tenant-a", creatorId: ownerCreator, name: "before");

        using var scope = _provider.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
        await using var unitOfWorkScope = manager.BeginScope();
        await unitOfWorkScope.StartAsync();

        var session = GetSession(unitOfWorkScope);
        var entity = (await session.From<PalOrmProbeDoc>()
                .Where($"id = {rowId}")
                .ToListAsync())
            .Single();
        entity.Name = "after";

        var denied = await session.UpdateAsync(entity, $"creator_id = {currentUser} AND is_deleted = FALSE");
        denied.Should().Be(0, "the ownership predicate on the final write command must match zero rows");

        var allowed = await session.UpdateAsync(entity, $"creator_id = {ownerCreator} AND is_deleted = FALSE");
        allowed.Should().Be(1, "the matching ownership predicate must still let the write through");

        await unitOfWorkScope.CompleteAsync();

        ReadDocName(rowId).Should().Be("after", "only the guarded, ownership-matching write is persisted");
    }

    [Fact]
    public async Task Guard_probe_delete_with_mismatched_predicate_affects_zero_rows_and_keeps_row()
    {
        var rowId = Guid.NewGuid();
        var ownerCreator = Guid.NewGuid();
        var currentUser = Guid.NewGuid();
        SeedDoc(rowId, tenantId: "tenant-a", creatorId: ownerCreator, name: "victim");

        using var scope = _provider.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
        await using var unitOfWorkScope = manager.BeginScope();
        await unitOfWorkScope.StartAsync();

        var session = GetSession(unitOfWorkScope);
        var denied = await session.DeleteAsync<PalOrmProbeDoc>(rowId, $"creator_id = {currentUser}");
        denied.Should().Be(0, "the ownership predicate on the final DELETE must match zero rows");

        var allowed = await session.DeleteAsync<PalOrmProbeDoc>(rowId, $"creator_id = {ownerCreator}");
        allowed.Should().Be(1, "the matching ownership predicate must still let the delete through");

        await unitOfWorkScope.CompleteAsync();

        DocExists(rowId).Should().BeFalse("the guarded, ownership-matching delete is the only physical delete that happened");
    }

    private static DataSession<PostgreSqlProvider> GetSession(IUnitOfWorkScope unitOfWorkScope)
        => ((PalOrmUnitOfWork<PostgreSqlProvider>)unitOfWorkScope.UnitOfWork).Session
            ?? throw new InvalidOperationException("The PalORM session must exist after StartAsync.");

    private void SeedDoc(Guid id, string tenantId, Guid creatorId, string name)
    {
        using var connection = new NpgsqlConnection(_postgres);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            $"""
            INSERT INTO "{_schemaName}".palorm_probe_doc
                (id, tenant_id, name, is_deleted, concurrency_stamp, creator_id, creation_time)
            VALUES
                (@id, @tenant_id, @name, false, @stamp, @creator_id, @creation_time)
            """;
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("name", name);
        command.Parameters.AddWithValue("stamp", "stamp-0");
        command.Parameters.AddWithValue("creator_id", creatorId);
        command.Parameters.AddWithValue("creation_time", DateTime.UtcNow);
        command.ExecuteNonQuery();
    }

    private string? ReadDocName(Guid id)
    {
        using var connection = new NpgsqlConnection(_postgres);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"""SELECT name FROM "{_schemaName}".palorm_probe_doc WHERE id = @id""";
        command.Parameters.AddWithValue("id", id);
        return command.ExecuteScalar() as string;
    }

    private bool DocExists(Guid id)
    {
        using var connection = new NpgsqlConnection(_postgres);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"""SELECT COUNT(*) FROM "{_schemaName}".palorm_probe_doc WHERE id = @id""";
        command.Parameters.AddWithValue("id", id);
        return Convert.ToInt64(command.ExecuteScalar()) == 1;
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
