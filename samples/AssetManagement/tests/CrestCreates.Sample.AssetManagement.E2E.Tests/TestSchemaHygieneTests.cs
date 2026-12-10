using CrestCreates.TestServices;
using FluentAssertions;
using Npgsql;
using Xunit;

namespace CrestCreates.Sample.AssetManagement.E2E.Tests;

/// <summary>
/// P6 Q5：测试 schema 生命周期卫生。每个候选宿主工厂独占自己的 runtime schema，
/// Dispose 时必须删除；异常路径（断言失败/Initialize 失败）由
/// <see cref="CrestCreates.TestServices.PostgreSqlTestSchemaCleanup"/> 的进程退出兜底，
/// SIGKILL 遗留由 scripts/drop-orphaned-test-schemas.sh 回收。
/// </summary>
public sealed class TestSchemaHygieneTests
{
    [Fact]
    public async Task Candidate_factory_dispose_drops_its_runtime_schema()
    {
        var connectionString = Environment.GetEnvironmentVariable("ASSET_MANAGEMENT_RUNTIME_CONNECTION_STRING")
            ?? throw new InvalidOperationException(
                "ASSET_MANAGEMENT_RUNTIME_CONNECTION_STRING must point at the durable PostgreSQL test service.");
        string schema;
        using (var factory = new AssetCandidateWebApplicationFactory())
        {
            schema = factory.RuntimeSchema;
            using var client = factory.CreateClient();
            SchemaExists(connectionString, schema).Should().BeTrue(
                "host startup applies the runtime migrations into the factory-owned schema");
        }

        SchemaExists(connectionString, schema).Should().BeFalse(
            "disposing the factory must drop its runtime schema instead of leaking it into the shared service");
        await Task.CompletedTask;
    }

    [Fact]
    public void Failed_drop_keeps_registration_so_the_exit_failsafe_retries()
    {
        // P6-N01：DROP 失败不得提前注销——登记保留到进程退出兜底重试，且失败可观察。
        const string unreachable = "Host=127.0.0.1;Port=1;Database=fixture;Username=fixture;Timeout=1";
        var schema = $"crest_hygiene_probe_{Guid.NewGuid():N}";
        PostgreSqlTestSchemaCleanup.Register(unreachable, schema);

        PostgreSqlTestSchemaCleanup.TryDrop(unreachable, schema).Should().BeFalse();

        PostgreSqlTestSchemaCleanup.RegisteredCount.Should().BeGreaterThanOrEqualTo(1,
            "a failed drop must keep the registration so the process-exit failsafe retries it");
        PostgreSqlTestSchemaCleanup.CleanupFailures.Should().Contain(
            failure => failure.Contains(schema, StringComparison.Ordinal),
            "cleanup failures must leave an observable diagnostic record");
    }

    private static bool SchemaExists(string connectionString, string schema)
    {
        using var connection = new NpgsqlConnection(connectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "select count(*) from pg_namespace where nspname = @name";
        command.Parameters.AddWithValue("name", schema);
        return Convert.ToInt64(command.ExecuteScalar()) > 0;
    }
}
