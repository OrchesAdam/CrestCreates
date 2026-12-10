using CrestCreates.Authorization.Abstractions;
using CrestCreates.Data.Abstractions;
using CrestCreates.Data.PalORM.Extensions;
using CrestCreates.Data.PalORM.Repositories;
using CrestCreates.Data.PalORM.UnitOfWork;
using CrestCreates.Domain.DataFilter;
using CrestCreates.Domain.DomainEvents;
using CrestCreates.Domain.Exceptions;
using CrestCreates.MultiTenancy.Abstract;
using CrestCreates.Sample.AssetManagement.Contracts;
using CrestCreates.Sample.AssetManagement.Domain;
using CrestCreates.Sample.AssetManagement.Domain.Entities;
using CrestCreates.TestServices;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using PalORM;
using PalORM.PostgreSql;
using Xunit;

namespace CrestCreates.PalORM.Materialization.Tests;

/// <summary>
/// #197 P4a S-A6 runtime gate: the real <see cref="Asset"/> aggregate (private setters, stamped static
/// factory, ORM-free Domain assembly) runs through the real PalORM repository against PostgreSQL via
/// the Crest-emitted external mapping declaration. The table only exists if the PalORM generator
/// consumed the declaration produced by the CRUD precompile chain — the route B claim under test.
/// </summary>
public class MaterializedAssetRuntimeTests : IAsyncLifetime
{
    private const string TenantA = "tenant-a";
    private const string TenantB = "tenant-b";

    private readonly string _postgres = ExternalTestServices.RequiredConnectionString(
        "CREST_PALORM_TEST_PG_CONNECTION", "PostgreSQL 16");
    private readonly string _schema = $"p4a_sa6_{Guid.NewGuid():N}";
    private readonly Guid _actor = Guid.Parse("3d2f4aec-8a9b-4b7e-9c1d-0f6a8b7c5d4e");
    private readonly RecordingDomainEventPublisher _publisher = new();
    private readonly MutableCurrentTenant _tenant = new();
    private readonly MutableCurrentUser _user = new();
    private readonly DataFilterState _dataFilter = new();

    private ServiceProvider _provider = null!;
    private DataSession<PostgreSqlProvider> _session = null!;

    private string ConnectionString =>
        $"{_postgres};Search Path={_schema};Application Name=crest-p4a-sa6;Pooling=false";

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
    public async Task External_mapping_creates_the_table_and_rehydrates_the_aggregate()
    {
        (await _session.ValidateSchemaAsync<Asset>()).Should().BeEmpty(
            "the PalORM generator must consume the Crest-emitted declaration in the same CoreCompile");

        // The aggregate keeps private setters and no public parameterless constructor: materialization
        // can only succeed through the stamped factory.
        typeof(Asset).GetProperty(nameof(Asset.Name))!.SetMethod!.IsPrivate.Should().BeTrue();
        typeof(Asset).GetConstructor(Type.EmptyTypes).Should().BeNull();

        SetTenant(TenantA);
        var id = Guid.NewGuid();
        var organizationId = Guid.NewGuid();

        await WithWorkAsync(async scope =>
        {
            var repository = ResolveRepository(scope);
            var asset = new Asset(
                id, TenantA, "SA6-0001", "Drill", "sa6", "tools", organizationId, "bay-1",
                _actor.ToString());
            await repository.InsertAsync(asset);
        });

        await WithWorkAsync(async scope =>
        {
            var repository = ResolveRepository(scope);
            var loaded = await repository.GetAsync(id);
            loaded.Should().NotBeNull("the mapped row must materialize");
            if (loaded is null)
            {
                return;
            }

            loaded.Id.Should().Be(id);
            loaded.TenantId.Should().Be(TenantA);
            loaded.AssetTag.Should().Be("SA6-0001");
            loaded.Name.Should().Be("Drill");
            loaded.Location.Should().Be("bay-1");
            loaded.OrganizationId.Should().Be(organizationId);
            loaded.Status.Should().Be(AssetStatus.Available);
            loaded.DomainEvents.Should().BeEmpty("rehydration never replays historical events");

            // Private setters stay authoritative: the aggregate invariants still run.
            loaded.UpdateDetails("Drill 2", "sa6", "tools", "bay-2", _actor.ToString());
            loaded.Name.Should().Be("Drill 2");
        });
    }

    [Fact]
    public async Task Domain_events_stay_owned_by_the_aggregate_and_never_reach_the_store()
    {
        SetTenant(TenantA);
        var id = Guid.NewGuid();
        Asset? created = null;
        var publishedAtCommitBoundary = -1;
        var ownedAtCommitBoundary = -1;

        await WithWorkAsync(async scope =>
        {
            var repository = ResolveRepository(scope);
            created = Asset.Rehydrate(
                id, TenantA, "SA6-0002", "Lathe", "events", "tools", null, null,
                AssetStatus.Available, null, null, null, "sa6-stamp-events",
                DateTime.UtcNow.AddMinutes(-5), null, null, null);
            created.AddDomainEvent(new AssetProbeEvent("inserted", DateTime.UtcNow));
            await repository.InsertAsync(created);

            publishedAtCommitBoundary = _publisher.Events.Count;
            ownedAtCommitBoundary = created.DomainEvents.Count;
        });

        publishedAtCommitBoundary.Should().Be(0, "events publish only after the UoW commits");
        ownedAtCommitBoundary.Should().Be(1, "before publication the event belongs to the aggregate");
        _publisher.Events.OfType<AssetProbeEvent>().Should()
            .ContainSingle(domainEvent => domainEvent.Description == "inserted");
        created!.DomainEvents.Should().BeEmpty("publication clears the aggregate event list");

        ScalarLong(
            "SELECT COUNT(*) FROM information_schema.columns "
            + "WHERE table_schema = @schema AND table_name = 'p4a_sa6_assets' "
            + "AND column_name ILIKE '%domain%'",
            ("schema", _schema)).Should().Be(0, "serialization members are not persistence columns");
    }

    [Fact]
    public async Task Repository_rotates_the_stamp_and_rejects_a_stale_write()
    {
        SetTenant(TenantA);
        var id = Guid.NewGuid();
        await InsertSeedAsync(id, "SA6-0003");

        Asset? current = null;
        Asset? stale = null;
        await WithWorkAsync(async scope =>
        {
            var repository = ResolveRepository(scope);
            current = await repository.GetAsync(id);
            stale = await repository.GetAsync(id);
        });

        current.Should().NotBeNull();
        stale.Should().NotBeNull();
        var stampBefore = current!.ConcurrencyStamp;
        stale!.ConcurrencyStamp.Should().Be(stampBefore);

        await WithWorkAsync(async scope =>
        {
            var repository = ResolveRepository(scope);
            current.UpdateDetails("Drill 2", "sa6", "tools", "bay-9", _actor.ToString());
            current.ConcurrencyStamp.Should().Be(stampBefore,
                "the domain never rotates the persistence stamp on its own");
            await repository.UpdateAsync(current);
        });
        current.ConcurrencyStamp.Should().NotBe(stampBefore, "Update rotates the stamp");

        await WithWorkAsync(async scope =>
        {
            var repository = ResolveRepository(scope);
            stale.UpdateDetails("Drill stale", "sa6", "tools", "bay-10", _actor.ToString());
            Func<Task> update = () => repository.UpdateAsync(stale);
            await update.Should().ThrowAsync<CrestConcurrencyException>(
                "a stale stamp must fail the conditional write");
        });

        RawName(id).Should().Be("Drill 2", "the rejected stale write must not modify the row");
    }

    [Fact]
    public async Task Audit_stamping_and_the_tenant_gate_do_not_regress()
    {
        SetTenant(TenantA);
        var id = Guid.NewGuid();
        var otherActor = Guid.NewGuid();
        var sentinelCreation = new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        Asset? created = null;
        await WithWorkAsync(async scope =>
        {
            var repository = ResolveRepository(scope);
            created = Asset.Rehydrate(
                id, TenantA, "SA6-0004", "Press", "audit", "tools", null, null,
                AssetStatus.Available, null, null, null, "sa6-stamp-audit",
                sentinelCreation, DateTime.UtcNow, otherActor, otherActor);
            await repository.InsertAsync(created);
        });

        created!.CreatorId.Should().Be(_actor, "Insert stamps the current user as creator");
        created.CreationTime.Should().BeAfter(DateTime.UtcNow.AddMinutes(-1));
        created.LastModificationTime.Should().BeNull("the insert branch clears modification audit");
        created.LastModifierId.Should().BeNull();

        var foreignId = Guid.NewGuid();
        _tenant.Id = TenantB;
        await WithWorkAsync(async scope =>
        {
            var repository = ResolveRepository(scope);
            await repository.InsertAsync(new Asset(
                foreignId, TenantB, "SA6-B001", "Foreign", "tenant b", "tools", null, null,
                _actor.ToString()));
        });

        _tenant.Id = TenantA;
        await WithWorkAsync(async scope =>
        {
            var repository = ResolveRepository(scope);
            (await repository.GetAsync(foreignId)).Should().BeNull("cross-tenant rows stay invisible");
            var visible = await repository.GetListAsync();
            visible.Should().OnlyContain(asset => asset.TenantId == TenantA);
        });
    }

    [Fact]
    public async Task Organization_scope_keeps_own_organization_rows_and_hides_foreign_ones()
    {
        SetTenant(TenantA);
        var organization = Guid.NewGuid();
        var otherOrganization = Guid.NewGuid();
        var inOrganization = Guid.NewGuid();
        var foreign = Guid.NewGuid();

        await WithWorkAsync(async scope =>
        {
            var repository = ResolveRepository(scope);
            await repository.InsertAsync(new Asset(
                inOrganization, TenantA, "SA6-O001", "Own lab", "org", "tools", organization, null,
                _actor.ToString()));
            await repository.InsertAsync(new Asset(
                foreign, TenantA, "SA6-O002", "Other lab", "org", "tools", otherOrganization, null,
                _actor.ToString()));
        });

        _user.SetOrganizationScoped(_actor, organization);

        await WithWorkAsync(async scope =>
        {
            var repository = ResolveRepository(scope);
            var visible = await repository.GetListAsync();
            visible.Select(asset => asset.Id).Should().BeEquivalentTo(
                new[] { inOrganization },
                "the Organization scope keeps exactly the current organization's rows");
            (await repository.GetAsync(foreign)).Should().BeNull("other organizations stay invisible");
            (await repository.GetAsync(inOrganization)).Should().NotBeNull();
        });
    }

    private void SetTenant(string tenantId)
    {
        _tenant.Id = tenantId;
        _user.SetTenantMember(_actor);
    }

    private PalOrmRepository<Asset, Guid, PostgreSqlProvider> ResolveRepository(IServiceScope scope)
        => scope.ServiceProvider.GetRequiredService<PalOrmRepository<Asset, Guid, PostgreSqlProvider>>();

    private async Task InsertSeedAsync(Guid id, string tag)
    {
        await WithWorkAsync(async scope =>
        {
            var repository = ResolveRepository(scope);
            await repository.InsertAsync(new Asset(
                id, TenantA, tag, "Seed", "sa6", "tools", null, "bay-0", _actor.ToString()));
        });
    }

    // Start/complete/dispose must stay in one async frame: the UoW AsyncLocal execution frame does not
    // flow back into nested async helpers (known B3 constraint).
    private async Task WithWorkAsync(Func<IServiceScope, Task> body, bool complete = true)
    {
        using var scope = _provider.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
        await using var work = manager.BeginScope();
        await work.StartAsync();
        await body(scope);
        if (complete)
        {
            await work.CompleteAsync();
        }
    }

    private long ScalarLong(string sql, params (string Name, object? Value)[] parameters)
    {
        using var connection = new NpgsqlConnection(ConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return Convert.ToInt64(command.ExecuteScalar());
    }

    private string? RawName(Guid id)
    {
        using var connection = new NpgsqlConnection(ConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM p4a_sa6_assets WHERE id = @id";
        command.Parameters.AddWithValue("id", id);
        return command.ExecuteScalar() as string;
    }
}
