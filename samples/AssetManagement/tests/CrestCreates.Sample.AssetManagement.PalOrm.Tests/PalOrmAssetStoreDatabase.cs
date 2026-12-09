using System.Runtime.CompilerServices;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.Data.Abstractions;
using CrestCreates.Data.PalORM.Extensions;
using CrestCreates.Data.PalORM.Repositories;
using CrestCreates.Data.PalORM.UnitOfWork;
using CrestCreates.Domain.DataFilter;
using CrestCreates.Domain.DomainEvents;
using CrestCreates.MultiTenancy.Abstract;
using CrestCreates.Sample.AssetManagement.Domain.Entities;
using CrestCreates.Sample.AssetManagement.Persistence.PalOrm;
using CrestCreates.TestServices;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using PalORM;
using PalORM.PostgreSql;
using Xunit;

namespace CrestCreates.Sample.AssetManagement.PalOrm.Tests;

/// <summary>
/// P5 S1 夹具：真实 PostgreSQL 上按版本化脚本（asset_records_v1.sql）建业务表，
/// 每个测试类独占一个 schema；工作单元帧的开始/完成/释放在同一异步帧内闭合（B3 约束）。
/// </summary>
public sealed class PalOrmAssetStoreDatabase : IAsyncLifetime
{
    private readonly string _postgres = ExternalTestServices.RequiredConnectionString(
        "CREST_PALORM_TEST_PG_CONNECTION", "PostgreSQL 16");

    public string Schema { get; } = $"p5_s1_{Guid.NewGuid():N}";

    public string ConnectionString =>
        $"{_postgres};Search Path={Schema};Application Name=crest-p5-s1;Pooling=false";

    public MutableCurrentTenant Tenant { get; } = new();

    public MutableCurrentUser User { get; } = new();

    public RecordingDomainEventPublisher Publisher { get; } = new();

    public DataFilterState DataFilter { get; } = new();

    public ServiceProvider Provider { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        await using (var connection = new NpgsqlConnection(_postgres))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = $"CREATE SCHEMA IF NOT EXISTS \"{Schema}\"";
            await command.ExecuteNonQueryAsync();
        }

        await ApplyVersionedDdlAsync();

        var services = new ServiceCollection();
        services.AddSingleton<IDomainEventPublisher>(Publisher);
        services.AddSingleton<ICurrentTenant>(Tenant);
        services.AddSingleton<ICurrentUser>(User);
        services.AddSingleton(DataFilter);
        services.AddUnitOfWork();
        services.AddPalOrmUnitOfWork<PostgreSqlProvider>(_ => new DbOptions
        {
            ConnectionString = ConnectionString,
            ConnectionTimeout = TimeSpan.FromSeconds(5),
            CommandTimeout = TimeSpan.FromSeconds(30),
            MaxRetries = 0,
            CircuitBreakerThreshold = 0,
        });
        services.AddScoped<PalOrmAssetStore>();
        Provider = services.BuildServiceProvider();
    }

    public async Task DisposeAsync()
    {
        await Provider.DisposeAsync();
        await using var connection = new NpgsqlConnection(_postgres);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"DROP SCHEMA IF EXISTS \"{Schema}\" CASCADE";
        await command.ExecuteNonQueryAsync();
    }

    public void SetTenant(string tenantId, Guid actor)
    {
        Tenant.Id = tenantId;
        User.TenantId = tenantId;
        User.SetTenantMember(actor);
    }

    public PalOrmAssetStore Store(IServiceScope scope)
        => scope.ServiceProvider.GetRequiredService<PalOrmAssetStore>();

    /// <summary>单一异步帧内闭合 Start → body → Complete → Dispose（B3 约束）。</summary>
    public async Task<T> InWorkAsync<T>(Func<IServiceScope, Task<T>> body, bool complete = true)
    {
        using var scope = Provider.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
        await using var work = manager.BeginScope();
        await work.StartAsync();
        var result = await body(scope);
        if (complete)
        {
            await work.CompleteAsync();
        }

        return result;
    }

    public Task InWorkAsync(Func<IServiceScope, Task> body, bool complete = true)
        => InWorkAsync<bool>(async scope =>
        {
            await body(scope);
            return true;
        }, complete);

    /// <summary>映射 schema 闸门：版本化脚本必须覆盖 crest.4 外部映射声明的全部列。</summary>
    public async Task<IReadOnlyList<string>> ValidateAssetSchemaAsync()
    {
        // 生成器以模块初始化器注册表元数据；显式触发，避免注册时序依赖。
        RuntimeHelpers.RunModuleConstructor(typeof(PalOrmAssetStore).Module.ModuleHandle);
        await using var session = await DataSession<PostgreSqlProvider>.CreateAsync(DbOptions.Testing(ConnectionString));
        return await session.ValidateSchemaAsync<Asset>();
    }

    public async Task<object?> ScalarAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return await command.ExecuteScalarAsync();
    }

    private async Task ApplyVersionedDdlAsync()
    {
        var path = Path.Combine(
            RepositoryRoot(), "samples", "AssetManagement", "scripts", "sql", "asset_records_v1.sql");
        if (!File.Exists(path))
        {
            throw new InvalidOperationException($"The versioned business DDL is missing at {path}.");
        }

        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = await File.ReadAllTextAsync(path);
        await command.ExecuteNonQueryAsync();
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "CrestCreates.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException("Repository root (CrestCreates.slnx) was not found.");
    }
}

[CollectionDefinition("palorm-asset-store")]
public sealed class PalOrmAssetStoreCollection : ICollectionFixture<PalOrmAssetStoreDatabase>;
