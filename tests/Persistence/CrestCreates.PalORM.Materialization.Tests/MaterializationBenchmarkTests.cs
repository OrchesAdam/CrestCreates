using System.Diagnostics;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.Data.Abstractions;
using CrestCreates.Data.PalORM.Extensions;
using CrestCreates.Data.PalORM.Repositories;
using CrestCreates.Data.PalORM.UnitOfWork;
using CrestCreates.Domain.DataFilter;
using CrestCreates.Domain.DomainEvents;
using CrestCreates.MultiTenancy.Abstract;
using CrestCreates.Sample.AssetManagement.Domain;
using CrestCreates.Sample.AssetManagement.Domain.Entities;
using CrestCreates.TestServices;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using PalORM;
using PalORM.PostgreSql;
using Xunit;
using Xunit.Abstractions;

namespace CrestCreates.PalORM.Materialization.Tests;

/// <summary>
/// R4-02: isolated multi-round allocation-budget comparison on the same CLR shape.
/// <see cref="Asset"/> materializes through its stamped static factory;
/// <see cref="BaselineAssetRow"/> inherits the same base chain but materializes through the
/// object-initializer strategy (no factory key). The measurement is the end-to-end repository
/// materialization path (SQL execution, driver reads, repository, async machinery and collection
/// allocations on top of the factory itself) using the process-wide
/// <c>GC.GetTotalAllocatedBytes(precise: true)</c> counter; disabling parallelization only reduces,
/// it does not eliminate, host-thread noise. The hard assertions stay on determinism (row counts,
/// per-round stability) and a loose budget ("no clear allocation degradation from the static
/// factory"); timing is only recorded, and the observed ratio must not be read as StaticFactory
/// being intrinsically faster or leaner than the object initializer. If the stability assertion ever
/// flakes, improve the measurement isolation instead of loosening the budget.
/// </summary>
public class MaterializationBenchmarkTests : IAsyncLifetime
{
    private const string TenantA = "tenant-a";
    private const int RowCount = 500;
    private const int Rounds = 6;

    private enum Strategy
    {
        StaticFactory,
        ObjectInitializer
    }

    private readonly ITestOutputHelper _output;
    private readonly string _postgres = ExternalTestServices.RequiredConnectionString(
        "CREST_PALORM_TEST_PG_CONNECTION", "PostgreSQL 16");
    private readonly string _schema = $"p4a_r4_02_{Guid.NewGuid():N}";
    private readonly Guid _actor = Guid.Parse("7a1c9e3b-5d2f-4a8e-b6c4-1f0d9e8a7b6c");
    private readonly Guid _organization = Guid.Parse("4c8b2f6d-1e9a-4d3b-8f7e-2a5c0d9b1e8f");
    private readonly RecordingDomainEventPublisher _publisher = new();
    private readonly MutableCurrentTenant _tenant = new();
    private readonly MutableCurrentUser _user = new();
    private readonly DataFilterState _dataFilter = new();

    private ServiceProvider _provider = null!;
    private DataSession<PostgreSqlProvider> _session = null!;

    public MaterializationBenchmarkTests(ITestOutputHelper output)
    {
        _output = output;
    }

    private string ConnectionString =>
        $"{_postgres};Search Path={_schema};Application Name=crest-p4a-r4-02;Pooling=false";

    public async Task InitializeAsync()
    {
        await using (var connection = new NpgsqlConnection(_postgres))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = $"CREATE SCHEMA IF NOT EXISTS \"{_schema}\"";
            await command.ExecuteNonQueryAsync();
        }

        _session = await DataSession<PostgreSqlProvider>.CreateAsync(DbOptions.Testing(ConnectionString));
        await _session.MigrateAsync();

        var services = new ServiceCollection();
        services.AddSingleton<IDomainEventPublisher>(_publisher);
        services.AddSingleton<ICurrentTenant>(_tenant);
        services.AddSingleton<ICurrentUser>(_user);
        services.AddSingleton(_dataFilter);
        services.AddUnitOfWork();
        services.AddPalOrmUnitOfWork<PostgreSqlProvider>(_ => new DbOptions
        {
            ConnectionString = ConnectionString,
            ConnectionTimeout = TimeSpan.FromSeconds(5),
            CommandTimeout = TimeSpan.FromSeconds(30),
            MaxRetries = 0,
            CircuitBreakerThreshold = 0,
        });
        services.AddScoped(sp => new PalOrmRepository<Asset, Guid, PostgreSqlProvider>(
            sp.GetRequiredService<PalOrmUnitOfWork<PostgreSqlProvider>>(),
            sp.GetRequiredService<ICurrentTenant>(),
            sp.GetRequiredService<ICurrentUser>(),
            currentUserProvider: null,
            sp.GetRequiredService<DataFilterState>()));
        services.AddScoped(sp => new PalOrmRepository<BaselineAssetRow, Guid, PostgreSqlProvider>(
            sp.GetRequiredService<PalOrmUnitOfWork<PostgreSqlProvider>>(),
            sp.GetRequiredService<ICurrentTenant>(),
            sp.GetRequiredService<ICurrentUser>(),
            currentUserProvider: null,
            sp.GetRequiredService<DataFilterState>()));
        _provider = services.BuildServiceProvider();
    }

    public async Task DisposeAsync()
    {
        await _provider.DisposeAsync();
        await _session.DisposeAsync();
        await using var connection = new NpgsqlConnection(_postgres);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"DROP SCHEMA IF EXISTS \"{_schema}\" CASCADE";
        await command.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task Static_factory_materialization_stays_isolated_and_within_the_allocation_budget()
    {
        (await _session.ValidateSchemaAsync<BaselineAssetRow>()).Should().BeEmpty(
            "the second external mapping declaration must reach the PalORM generator");

        await SeedAsync();

        // Warm-up: JIT, connection setup and first-call statics stay outside the measured rounds.
        await RunMeasuredListAsync(Strategy.StaticFactory);
        await RunMeasuredListAsync(Strategy.ObjectInitializer);

        var samples = new Dictionary<Strategy, List<Sample>>
        {
            [Strategy.StaticFactory] = new(),
            [Strategy.ObjectInitializer] = new(),
        };

        for (var round = 0; round < Rounds; round++)
        {
            var order = round % 2 == 0
                ? new[] { Strategy.StaticFactory, Strategy.ObjectInitializer }
                : new[] { Strategy.ObjectInitializer, Strategy.StaticFactory };
            foreach (var strategy in order)
            {
                var sample = await RunMeasuredListAsync(strategy);
                sample.Count.Should().Be(RowCount, "every seeded row of the strategy's own table must materialize");
                samples[strategy].Add(sample);
                _output.WriteLine(
                    $"round {round} {strategy}: {sample.PerRow:F1} B/row over {sample.Count} rows "
                    + $"in {sample.Elapsed.TotalMilliseconds:F1} ms");
            }
        }

        foreach (var (strategy, readings) in samples)
        {
            var perRow = readings.Select(sample => sample.PerRow).ToArray();
            perRow.Min().Should().BeGreaterThan(0, "materializing rows must allocate");
            (perRow.Max() / perRow.Min()).Should().BeLessThanOrEqualTo(1.25,
                $"{strategy} per-row allocations must stay stable across rounds");
        }

        var staticFactory = samples[Strategy.StaticFactory].Average(sample => sample.PerRow);
        var objectInitializer = samples[Strategy.ObjectInitializer].Average(sample => sample.PerRow);
        staticFactory.Should().BeLessThanOrEqualTo(objectInitializer * 2,
            "on the same CLR shape the stamped factory must not cost more than twice the "
            + "object-initializer materialization");
        _output.WriteLine(
            $"mean: static factory {staticFactory:F1} B/row vs object initializer {objectInitializer:F1} B/row");
    }

    private async Task SeedAsync()
    {
        SetTenant(TenantA);
        await WithWorkAsync(async scope =>
        {
            var repository = ResolveAssetRepository(scope);
            for (var i = 0; i < RowCount; i++)
            {
                await repository.InsertAsync(new Asset(
                    Guid.NewGuid(), TenantA, $"R4-02-A{i:D4}", $"Asset {i}", "r4-02 benchmark",
                    "tools", _organization, $"bay-{i % 10}", _actor.ToString()));
            }
        });
        await WithWorkAsync(async scope =>
        {
            var repository = ResolveBaselineRepository(scope);
            for (var i = 0; i < RowCount; i++)
            {
                await repository.InsertAsync(new BaselineAssetRow
                {
                    Id = Guid.NewGuid(),
                    TenantId = TenantA,
                    AssetTag = $"R4-02-B{i:D4}",
                    Name = $"Baseline {i}",
                    Description = "r4-02 benchmark",
                    Category = "tools",
                    Location = $"bay-{i % 10}",
                    Status = AssetStatus.Available,
                    OrganizationId = _organization,
                    CreationTime = DateTime.UtcNow,
                });
            }
        });
    }

    private async Task<Sample> RunMeasuredListAsync(Strategy strategy)
    {
        Sample sample = default;
        await WithWorkAsync(async scope =>
        {
            if (strategy == Strategy.StaticFactory)
            {
                var repository = ResolveAssetRepository(scope);
                sample = await MeasureAsync(async () => (await repository.GetListAsync()).Count);
            }
            else
            {
                var repository = ResolveBaselineRepository(scope);
                sample = await MeasureAsync(async () => (await repository.GetListAsync()).Count);
            }
        });
        return sample;
    }

    private static async Task<Sample> MeasureAsync(Func<Task<int>> read)
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        var allocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
        var stopwatch = Stopwatch.StartNew();
        var count = await read();
        stopwatch.Stop();
        var allocated = GC.GetTotalAllocatedBytes(precise: true) - allocatedBefore;
        return new Sample(count, allocated, stopwatch.Elapsed);
    }

    private void SetTenant(string tenantId)
    {
        _tenant.Id = tenantId;
        _user.SetTenantMember(_actor);
    }

    private static PalOrmRepository<Asset, Guid, PostgreSqlProvider> ResolveAssetRepository(IServiceScope scope)
        => scope.ServiceProvider.GetRequiredService<PalOrmRepository<Asset, Guid, PostgreSqlProvider>>();

    private static PalOrmRepository<BaselineAssetRow, Guid, PostgreSqlProvider> ResolveBaselineRepository(
        IServiceScope scope)
        => scope.ServiceProvider.GetRequiredService<PalOrmRepository<BaselineAssetRow, Guid, PostgreSqlProvider>>();

    // Start/complete/dispose must stay in one async frame: the UoW AsyncLocal execution frame does not
    // flow back into nested async helpers (known B3 constraint).
    private async Task WithWorkAsync(Func<IServiceScope, Task> body)
    {
        using var scope = _provider.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
        await using var work = manager.BeginScope();
        await work.StartAsync();
        await body(scope);
        await work.CompleteAsync();
    }

    private readonly record struct Sample(int Count, long AllocatedBytes, TimeSpan Elapsed)
    {
        public double PerRow => (double)AllocatedBytes / Count;
    }
}
