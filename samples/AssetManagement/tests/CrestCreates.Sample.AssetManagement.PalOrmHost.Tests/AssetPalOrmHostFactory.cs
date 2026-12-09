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
    public const string CapReadinessValidatorTypeName =
        "CrestCreates.DistributedTransaction.CAP.BackgroundServices.CapPublishReadinessValidator, " +
        "CrestCreates.DistributedTransaction.CAP";

    private readonly string _serverConnectionString = ExternalTestServices.RequiredConnectionString(
        "ASSET_MANAGEMENT_RUNTIME_CONNECTION_STRING", "PostgreSQL 16");
    private readonly string? _palOrmConnectionStringOverride;
    private readonly bool _composeCap;

    public AssetPalOrmHostFactory(string? palOrmConnectionStringOverride = null, bool composeCap = false)
    {
        _palOrmConnectionStringOverride = palOrmConnectionStringOverride;
        _composeCap = composeCap;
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
        if (_composeCap)
        {
            // S4 拒绝矩阵负控：把真实 CAP 校验器注册进宿主，验证 palorm 模式在场即启动期拒绝。
            builder.ConfigureTestServices(services =>
            {
                var capType = Type.GetType(CapReadinessValidatorTypeName)
                    ?? throw new InvalidOperationException(
                        "The CAP readiness validator type must be loadable for the rejection matrix.");
                services.AddSingleton(capType, sp => Activator.CreateInstance(capType, sp)!);
            });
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
