using CrestCreates.DistributedTransaction.CAP.BackgroundServices;
using CrestCreates.DistributedTransaction.Composition;
using CrestCreates.Sample.AssetManagement.Host;
using CrestCreates.TestServices;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace CrestCreates.Sample.AssetManagement.PalOrmHost.Tests;

/// <summary>
/// P5 S2 host composition: the real AssetManagement host in palorm mode, backed by a dedicated
/// business schema on the shared PostgreSQL 16 service. The versioned business DDL is applied before
/// the host starts (PORM-I08: no startup production DDL) and both schemas are dropped on dispose.
/// </summary>
public sealed class AssetPalOrmHostFactory : WebApplicationFactory<Program>
{
    private readonly string _serverConnectionString = ExternalTestServices.RequiredConnectionString(
        "ASSET_MANAGEMENT_RUNTIME_CONNECTION_STRING", "PostgreSQL 16");
    private readonly string? _palOrmConnectionStringOverride;
    private readonly bool _composeCap;
    private readonly bool _exposeTestProbe;
    private readonly Action<IServiceCollection>? _testServices;

    public AssetPalOrmHostFactory(
        string? palOrmConnectionStringOverride = null,
        bool composeCap = false,
        Action<IServiceCollection>? testServices = null,
        bool exposeTestProbe = false)
    {
        _palOrmConnectionStringOverride = palOrmConnectionStringOverride;
        _composeCap = composeCap;
        _testServices = testServices;
        _exposeTestProbe = exposeTestProbe;
        // P6 Q5: register for the process-exit failsafe; DropSchemasAsync unregisters on the
        // normal path (including assertion failures, because test classes drop in DisposeAsync).
        PostgreSqlTestSchemaCleanup.Register(_serverConnectionString, BusinessSchema);
        PostgreSqlTestSchemaCleanup.Register(_serverConnectionString, RuntimeSchema);
    }

    public string ServerConnectionString => _serverConnectionString;

    public string BusinessSchema { get; } = $"p5_s2_{Guid.NewGuid():N}";

    public string RuntimeSchema { get; } = $"crest_asset_runtime_p5_{Guid.NewGuid():N}";

    public string DatabasePath { get; } = Path.Combine(Path.GetTempPath(), $"crest-assets-p5-{Guid.NewGuid():N}.db");

    public string BusinessConnectionString => new NpgsqlConnectionStringBuilder(_serverConnectionString)
    {
        SearchPath = BusinessSchema,
        Pooling = false
    }.ConnectionString;

    public async Task PrepareBusinessSchemaAsync()
    {
        await using (var connection = new NpgsqlConnection(
            new NpgsqlConnectionStringBuilder(_serverConnectionString) { Pooling = false }.ConnectionString))
        {
            await connection.OpenAsync();
            await using var create = connection.CreateCommand();
            create.CommandText = $"CREATE SCHEMA IF NOT EXISTS \"{BusinessSchema}\"";
            await create.ExecuteNonQueryAsync();
        }

        await using (var connection = new NpgsqlConnection(BusinessConnectionString))
        {
            await connection.OpenAsync();
            foreach (var script in new[]
                     {
                         "asset_records_v1.sql",
                         "asset_catalog_entries_v1.sql",
                         "asset_record_change_effects_v1.sql"
                     })
            {
                await using var command = connection.CreateCommand();
                command.CommandText = await File.ReadAllTextAsync(ScriptPath(script));
                await command.ExecuteNonQueryAsync();
            }
        }
    }

    public async Task DropSchemasAsync()
    {
        try
        {
            await using var connection = new NpgsqlConnection(
                new NpgsqlConnectionStringBuilder(_serverConnectionString) { Pooling = false }.ConnectionString);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = $"DROP SCHEMA IF EXISTS \"{BusinessSchema}\" CASCADE; DROP SCHEMA IF EXISTS \"{RuntimeSchema}\" CASCADE";
            await command.ExecuteNonQueryAsync();
        }
        catch (NpgsqlException)
        {
            // Cleanup is best-effort so a failed assertion never hides behind schema teardown.
        }
        finally
        {
            PostgreSqlTestSchemaCleanup.TryDrop(_serverConnectionString, BusinessSchema);
            PostgreSqlTestSchemaCleanup.TryDrop(_serverConnectionString, RuntimeSchema);
        }
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        var contentRoot = Path.GetDirectoryName(typeof(Program).Assembly.Location)!;
        builder.UseContentRoot(contentRoot);
        builder.UseSetting("AssetManagement:DatabasePath", DatabasePath);
        builder.UseSetting("AssetManagement:RuntimeConnectionString", _serverConnectionString);
        builder.UseSetting("AssetManagement:RuntimeSchema", RuntimeSchema);
        builder.UseSetting("AssetManagement:GoldenScenarioProfile", "palorm");
        builder.UseSetting(
            "AssetManagement:PalOrmConnectionString",
            _palOrmConnectionStringOverride ?? _serverConnectionString);
        builder.UseSetting("AssetManagement:PalOrmSchema", BusinessSchema);
        if (_exposeTestProbe)
        {
            // 显式测试宿主等价开关（生产宿主以 ASSET_MANAGEMENT_P5_TEST_HOST=1 环境变量表达）。
            builder.UseSetting("AssetManagement:P5TestHost", "1");
        }

        if (_composeCap)
        {
            // G5-R1-01 负控：与真实 AddCrestCapDistributedTransaction 完全一致的相关 DI 注册形状
            // ——显式组合标记 + CapPublishReadinessValidator HostedService（真实入口的标记注册由
            // CAP 侧单测 CapCompositionMarkerTests 锚定）。palorm 宿主必须在托管服务启动前拒绝。
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton(new DistributedTransactionCompositionMarker
                {
                    ProviderName = DistributedTransactionCompositionMarker.CapProvider
                });
                services.AddHostedService<CapPublishReadinessValidator>();
            });
        }

        if (_testServices is not null)
        {
            builder.ConfigureTestServices(_testServices);
        }
    }

    private static string ScriptPath(string fileName)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "CrestCreates.slnx")))
        {
            directory = directory.Parent;
        }

        var root = directory?.FullName
            ?? throw new InvalidOperationException("Repository root (CrestCreates.slnx) was not found.");
        return Path.Combine(root, "samples", "AssetManagement", "scripts", "sql", fileName);
    }
}
