using CrestCreates.Data.Abstractions;
using CrestCreates.Domain.Exceptions;
using CrestCreates.Domain.Repositories;
using CrestCreates.Domain.Shared.Enums;
using CrestCreates.Sample.AssetManagement.Catalog.Domain;
using CrestCreates.Sample.AssetManagement.Host;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace CrestCreates.Sample.AssetManagement.PalOrmHost.Tests;

/// <summary>
/// P5 S5（JIT 部分）：同请求业务行 + Outbox 提交、消费效果恰好一次（含丢失确认后的重复投递）、
/// 并发租户隔离与 stale-stamp 拒绝。进程 kill / 重启重放见 S5b 崩溃恢复套件。
/// </summary>
[Collection("palorm-host")]
public sealed class PalOrmBusinessOutboxChainTests : IAsyncLifetime
{
    private const string TenantA = "tenant-a";
    private const string TenantB = "tenant-b";
    private const string TenantHeader = "X-Asset-Tenant";
    private const string UserHeader = "X-Asset-User";
    private const string RolesHeader = "X-Asset-Roles";

    // 本套件经 P5 写入探针驱动业务链路：显式开启测试宿主开关（普通宿主不注册该探针）。
    private readonly AssetPalOrmHostFactory _factory = new(exposeTestProbe: true);

    public async Task InitializeAsync()
    {
        await _factory.PrepareBusinessSchemaAsync();
        using var client = _factory.CreateClient();
    }

    public async Task DisposeAsync()
    {
        await _factory.DisposeAsync();
        await _factory.DropSchemasAsync();
    }

    [Fact]
    public async Task A_record_change_request_commits_the_business_row_the_outbox_row_and_one_effect()
    {
        using var client = _factory.CreateClient();
        var (entryId, messageId) = await PostRecordChangeAsync(client, TenantA, $"P5-CHAIN-{Guid.NewGuid():N}");

        BusinessScalar(
            "select count(*) from asset_catalog_entries where id = @id and tenant_id = @tenant",
            ("id", entryId), ("tenant", TenantA)).Should().Be(1);
        (await WaitForOutboxDeliveredAsync(messageId, minimumAttempts: 1)).Should().BeTrue(
            "the host dispatcher must deliver the committed durable fact");
        EffectCount(messageId).Should().Be(1);
        EffectTenant(messageId).Should().Be(TenantA);
    }

    [Fact]
    public async Task Redelivery_after_a_lost_ack_keeps_a_single_consumer_effect()
    {
        using var client = _factory.CreateClient();
        var (_, messageId) = await PostRecordChangeAsync(client, TenantA, $"P5-REDELIVER-{Guid.NewGuid():N}");

        (await WaitForOutboxDeliveredAsync(messageId, minimumAttempts: 1)).Should().BeTrue();
        EffectCount(messageId).Should().Be(1);

        ResetOutboxToPending(messageId);
        (await WaitForOutboxDeliveredAsync(messageId, minimumAttempts: 2)).Should().BeTrue(
            "the simulated lost ack must make the same durable fact eligible again");
        EffectCount(messageId).Should().Be(1, "the consumer effect CAS makes redelivery effect-once");
    }

    [Fact]
    public async Task Concurrent_record_changes_keep_tenant_isolation_and_outbox_integrity()
    {
        using var client = _factory.CreateClient();
        var tenantACode = $"P5-CONC-A-{Guid.NewGuid():N}";
        var tenantBCode = $"P5-CONC-B-{Guid.NewGuid():N}";

        var results = await Task.WhenAll(
            PostRecordChangeAsync(client, TenantA, tenantACode),
            PostRecordChangeAsync(client, TenantB, tenantBCode));

        foreach (var (entryId, messageId, tenant) in new[]
                 {
                     (results[0].EntryId, results[0].MessageId, TenantA),
                     (results[1].EntryId, results[1].MessageId, TenantB)
                 })
        {
            var other = tenant == TenantA ? TenantB : TenantA;
            BusinessScalar(
                "select count(*) from asset_catalog_entries where id = @id and tenant_id = @tenant",
                ("id", entryId), ("tenant", tenant)).Should().Be(1);
            BusinessScalar(
                "select count(*) from asset_catalog_entries where id = @id and tenant_id = @tenant",
                ("id", entryId), ("tenant", other)).Should().Be(0, "concurrent writes must not cross tenants");
            (await WaitForOutboxDeliveredAsync(messageId, minimumAttempts: 1)).Should().BeTrue();
            EffectCount(messageId).Should().Be(1);
            EffectTenant(messageId).Should().Be(tenant);
        }
    }

    [Fact]
    public async Task A_stale_stamp_update_is_rejected_after_the_first_writer_commits()
    {
        using var client = _factory.CreateClient();
        var (entryId, _) = await PostRecordChangeAsync(client, TenantA, $"P5-STAMP-{Guid.NewGuid():N}");

        AssetCatalogEntry first;
        AssetCatalogEntry second;
        using (var scope = _factory.Services.CreateScope())
        {
            SetIdentity(scope);
            var manager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
            await using var work = manager.BeginScope();
            await work.StartAsync();
            var repository = scope.ServiceProvider.GetRequiredService<ICrestRepositoryBase<AssetCatalogEntry, Guid>>();
            first = (await repository.GetAsync(entryId))!;
            second = (await repository.GetAsync(entryId))!;
            await work.CompleteAsync();
        }

        first.Should().NotBeNull();
        second.Should().NotBeNull();

        (await TryUpdateAsync(first, "winner")).Should().BeNull();
        var staleFailure = await TryUpdateAsync(second, "loser");
        staleFailure.Should().BeOfType<CrestConcurrencyException>(
            "the second writer's stamp predicate must match zero rows");
    }

    private async Task<(Guid EntryId, string MessageId)> PostRecordChangeAsync(HttpClient client, string tenant, string code)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            $"/api/p5/asset-record-change?code={Uri.EscapeDataString(code)}&name={Uri.EscapeDataString("p5 " + code)}");
        request.Headers.Add(TenantHeader, tenant);
        request.Headers.Add(UserHeader, "p5-user");
        request.Headers.Add(RolesHeader, "asset-manager");
        using var response = await client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        response.EnsureSuccessStatusCode();
        var parts = text.Split(' ', 2);
        return (Guid.Parse(parts[0]), parts[1]);
    }

    private async Task<Exception?> TryUpdateAsync(AssetCatalogEntry entity, string name)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        SetIdentity(scope.ServiceProvider);
        var manager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
        await using var work = manager.BeginScope();
        await work.StartAsync();
        var repository = scope.ServiceProvider.GetRequiredService<ICrestRepositoryBase<AssetCatalogEntry, Guid>>();
        try
        {
            entity.Name = name;
            await repository.UpdateAsync(entity);
            await work.CompleteAsync();
            return null;
        }
        catch (Exception exception)
        {
            return exception;
        }
    }

    private static void SetIdentity(IServiceScope scope) => SetIdentity(scope.ServiceProvider);

    private static void SetIdentity(IServiceProvider provider)
        => provider.GetRequiredService<AssetExecutionIdentity>().Set(
            TenantA, "p5-manager", dataScope: DataScope.Tenant);

    private async Task<bool> WaitForOutboxDeliveredAsync(string messageId, int minimumAttempts)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(20);
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (RuntimeScalar(
                    "select count(*) from runtime_outbox_messages " +
                    "where message_id = @id and status = 2 and attempt_count >= @attempts",
                    ("id", messageId), ("attempts", minimumAttempts)) == 1)
            {
                return true;
            }

            await Task.Delay(100);
        }

        return false;
    }

    private void ResetOutboxToPending(string messageId)
        => RuntimeExecute(
            "update runtime_outbox_messages set status = 0, lease_owner_id = null, lease_expires_at = null, " +
            "delivered_at = null, dead_lettered_at = null, terminal_lease_owner_id = null, " +
            "terminal_fencing_token = null, terminal_failure_code = null, last_failure_code = null, " +
            "last_failure_at = null, available_at = clock_timestamp() where message_id = @id",
            ("id", messageId));

    private long EffectCount(string messageId)
        => BusinessScalar(
            "select count(*) from asset_record_change_effects where message_id = @id", ("id", messageId));

    private string? EffectTenant(string messageId)
        => BusinessString(
            "select tenant_id from asset_record_change_effects where message_id = @id", ("id", messageId));

    private long BusinessScalar(string sql, params (string Name, object? Value)[] parameters)
        => Scalar(_factory.BusinessConnectionString, sql, parameters);

    private string? BusinessString(string sql, params (string Name, object? Value)[] parameters)
        => String(_factory.BusinessConnectionString, sql, parameters);

    private long RuntimeScalar(string sql, params (string Name, object? Value)[] parameters)
        => Scalar(RuntimeConnectionString(), sql, parameters);

    private void RuntimeExecute(string sql, params (string Name, object? Value)[] parameters)
        => Execute(RuntimeConnectionString(), sql, parameters);

    private string RuntimeConnectionString()
        => new NpgsqlConnectionStringBuilder(_factory.BusinessConnectionString)
        {
            SearchPath = _factory.RuntimeSchema
        }.ConnectionString;

    private static long Scalar(string connectionString, string sql, params (string Name, object? Value)[] parameters)
        => Convert.ToInt64(Execute(connectionString, sql, parameters, scalar: true));

    private static string? String(string connectionString, string sql, params (string Name, object? Value)[] parameters)
        => Execute(connectionString, sql, parameters, scalar: true) as string;

    private static object? Execute(
        string connectionString, string sql, (string Name, object? Value)[] parameters, bool scalar = false)
    {
        using var connection = new NpgsqlConnection(connectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return scalar ? command.ExecuteScalar() : command.ExecuteNonQuery();
    }
}
