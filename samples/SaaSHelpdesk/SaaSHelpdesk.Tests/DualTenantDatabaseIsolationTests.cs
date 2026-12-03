using CrestCreates.Data.Abstractions;
using CrestCreates.Domain.DataFilter;
using CrestCreates.Domain.DomainEvents;
using CrestCreates.Domain.Permission;
using CrestCreates.Domain.Shared;
using CrestCreates.Domain.Repositories;
using CrestCreates.MultiTenancy;
using CrestCreates.MultiTenancy.Abstract;
using CrestCreates.MultiTenancy.Middleware;
using CrestCreates.MultiTenancy.Providers;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using CrestCreates.TestServices;
using Npgsql;
using SaaSHelpdesk.Domain.Entities;
using SaaSHelpdesk.Domain.Shared.Enums;
using SaaSHelpdesk.EntityFrameworkCore;
using SaaSHelpdesk.EntityFrameworkCore.Modules;
using SaaSHelpdesk.EntityFrameworkCore.TenantSchema;

namespace SaaSHelpdesk.Tests;

/// <summary>
/// Issue #129 H04/H07: two registered tenants with different PostgreSQL schemas. The service graph is
/// composed from the real application-owned persistence module, so the production
/// <c>AddDbContext</c> options factory (current tenant connection string) and the unique unit-of-work
/// kernel are exercised — the shared-connection fixture is only single-tenant evidence.
/// </summary>
public class DualTenantDatabaseIsolationTests : IAsyncLifetime
{
    private readonly string _serverConnection =
        ExternalTestServices.RequiredConnectionString("CREST_HELPDESK_TEST_PG_CONNECTION", "PostgreSQL 16");

    private string _baseConnection = null!;
    private string _hostSchema = null!;
    private string _tenantSchema = null!;
    private string _hostConnection = null!;
    private string _tenantConnection = null!;
    private ServiceProvider _provider = null!;
    private Guid _hostTenantId;
    private Guid _tenantId;
    private Guid _hostCustomerId;
    private Guid _tenantCustomerId;

    public async Task InitializeAsync()
    {
        var baseConnection = _serverConnection;
        _baseConnection = baseConnection;
        var hostSchema = "host_" + Guid.NewGuid().ToString("N")[..10];
        var tenantSchema = "tenant_" + Guid.NewGuid().ToString("N")[..10];
        _hostSchema = hostSchema;
        _tenantSchema = tenantSchema;
        CreateSchema(baseConnection, hostSchema);
        CreateSchema(baseConnection, tenantSchema);
        _hostConnection = baseConnection + ";Search Path=" + hostSchema;
        _tenantConnection = baseConnection + ";Search Path=" + tenantSchema;

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Default"] = _hostConnection,
            })
            .Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddLogging();
        services.AddScoped<DataFilterState>();
        services.AddScoped<IDomainEventPublisher, NoOpDomainEventPublisher>();
        new EntityFrameworkCoreModule().OnConfigureServices(services);
        services.AddMultiTenancy();
        services.AddTenantResolvers(TenantResolutionStrategy.Header);
        services.AddSingleton<ICurrentTenant, CurrentTenant>();
        services.AddSingleton<ITenantProvider, RepositoryTenantProvider>();
        _provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });

        _hostTenantId = Guid.NewGuid();
        _tenantId = Guid.NewGuid();
        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HelpdeskDbContext>();
            await db.Database.GetService<IRelationalDatabaseCreator>().CreateTablesAsync();
            db.Tenants.Add(new Tenant(_hostTenantId, "host")
            {
                DisplayName = "Host",
                IsActive = true,
                LifecycleState = TenantLifecycleState.Active,
            });
            await db.SaveChangesAsync();
            var repository = scope.ServiceProvider.GetRequiredService<CrestCreates.Domain.Repositories.Permission.ITenantRepository>();
            var tenant = new Tenant(_tenantId, "tenant-b")
            {
                DisplayName = "Tenant B",
                IsActive = true,
                LifecycleState = TenantLifecycleState.Active,
            };
            tenant.SetDefaultConnectionString(_tenantConnection);
            await repository.InsertAsync(tenant);
            _hostCustomerId = Guid.NewGuid();
            db.Customers.Add(new Customer(_hostCustomerId, "Host Customer", "host@example.com", _hostTenantId));
            await db.SaveChangesAsync();
        }

        _tenantCustomerId = Guid.NewGuid();
        await using var tenantDb = new HelpdeskTenantDbContext(TenantOptionsFor(_tenantConnection));
        await tenantDb.Database.MigrateAsync();
        tenantDb.Customers.Add(
            new Customer(_tenantCustomerId, "Tenant Customer", "tenant@example.com", _tenantId));
        await tenantDb.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        if (_provider is not null)
        {
            await _provider.DisposeAsync();
        }

        await using var connection = new NpgsqlConnection(_baseConnection);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            DROP SCHEMA IF EXISTS "{_hostSchema}" CASCADE;
            DROP SCHEMA IF EXISTS "{_tenantSchema}" CASCADE;
            """;
        await command.ExecuteNonQueryAsync();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Tenant_connection_cannot_open_with_a_missing_or_stale_reservation(bool stale)
    {
        await using (var scope = _provider.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HelpdeskDbContext>();
            var tenant = await db.Tenants.IgnoreQueryFilters().SingleAsync(item => item.Id == _tenantId);
            db.Entry(tenant).Property<string>("DatabaseTargetKey").CurrentValue = stale ? "stale-target" : null!;
            await db.SaveChangesAsync();
        }

        await using var requestScope = _provider.CreateAsyncScope();
        var currentTenant = requestScope.ServiceProvider.GetRequiredService<ICurrentTenant>();
        using (await currentTenant.ChangeAsync(_tenantId.ToString()))
        {
            var action = async () =>
            {
                var db = requestScope.ServiceProvider.GetRequiredService<HelpdeskDbContext>();
                await db.Database.OpenConnectionAsync();
            };
            await action.Should().ThrowAsync<InvalidOperationException>()
                .WithMessage("*no longer matches its reservation*");
        }
    }

    [Fact]
    public async Task Tenant_migration_guard_rejects_a_stale_reservation_before_schema_changes()
    {
        await using (var scope = _provider.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HelpdeskDbContext>();
            var tenant = await db.Tenants.IgnoreQueryFilters().SingleAsync(item => item.Id == _tenantId);
            db.Entry(tenant).Property<string>("DatabaseTargetKey").CurrentValue = "stale-migration-target";
            await db.SaveChangesAsync();
        }

        await using var requestScope = _provider.CreateAsyncScope();
        var migrator = requestScope.ServiceProvider.GetRequiredService<CrestCreates.MultiTenancy.Abstract.ITenantSchemaMigrator>();
        var result = await migrator.RunAsync(new TenantInitializationContext
        {
            TenantId = _tenantId,
            TenantName = "stale-migration",
            ConnectionString = _tenantConnection,
            CorrelationId = Guid.NewGuid().ToString(),
        });

        result.Success.Should().BeFalse();
        result.Error.Should().Contain("reservation");
    }

    [Fact]
    public async Task Sync_tenant_connection_cannot_open_with_a_stale_reservation()
    {
        await using (var scope = _provider.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HelpdeskDbContext>();
            var tenant = await db.Tenants.IgnoreQueryFilters().SingleAsync(item => item.Id == _tenantId);
            db.Entry(tenant).Property<string>("DatabaseTargetKey").CurrentValue = "stale-target";
            await db.SaveChangesAsync();
        }

        await using var requestScope = _provider.CreateAsyncScope();
        var currentTenant = requestScope.ServiceProvider.GetRequiredService<ICurrentTenant>();
        using (await currentTenant.ChangeAsync(_tenantId.ToString()))
        {
            var action = () =>
            {
                var db = requestScope.ServiceProvider.GetRequiredService<HelpdeskDbContext>();
                db.Database.OpenConnection();
            };
            action.Should().Throw<InvalidOperationException>()
                .WithMessage("*no longer matches its reservation*");
        }
    }

    [Fact]
    public async Task Tenant_connection_change_without_a_new_reservation_is_rejected_before_data_access()
    {
        var changedConnection = _baseConnection + ";Search Path=unreserved_" + Guid.NewGuid().ToString("N")[..10];
        await using (var scope = _provider.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HelpdeskDbContext>();
            var connection = await db.TenantConnectionStrings.SingleAsync(item =>
                item.TenantId == _tenantId && item.Name == TenantConnectionString.DefaultName);
            connection.SetValue(changedConnection);
            await db.SaveChangesAsync();
        }

        await using var requestScope = _provider.CreateAsyncScope();
        var currentTenant = requestScope.ServiceProvider.GetRequiredService<ICurrentTenant>();
        using (await currentTenant.ChangeAsync(_tenantId.ToString()))
        {
            var action = async () =>
            {
                var db = requestScope.ServiceProvider.GetRequiredService<HelpdeskDbContext>();
                await db.Database.OpenConnectionAsync();
            };
            await action.Should().ThrowAsync<InvalidOperationException>()
                .WithMessage("*no longer matches its reservation*");
        }
    }

    [Fact]
    public async Task H04_registered_tenants_select_their_own_schema_and_ticket_writes_reads_are_isolated()
    {
        (await ConnectionForTenantAsync(_hostTenantId)).Should().Contain("host_",
            "the production AddDbContext options factory must select the tenant's connection string");
        (await ConnectionForTenantAsync(_tenantId)).Should().Contain("tenant_");

        await InsertTicketAsync(_tenantId, _tenantCustomerId, "tenant b ticket");
        await InsertTicketAsync(_hostTenantId, _hostCustomerId, "host ticket");

        (await ReadTitlesAsync(_tenantId)).Should().Equal("tenant b ticket");
        (await ReadTitlesAsync(_hostTenantId)).Should().Equal("host ticket");
        (await CountTicketsAsync(_tenantConnection)).Should().Be(1);
        (await CountTicketsAsync(_hostConnection)).Should().Be(1);
    }

    [Fact]
    public async Task H04_header_resolution_must_not_pin_the_host_database_in_the_request_scope()
    {
        await InsertTicketAsync(_hostTenantId, _hostCustomerId, "host-only-secret-ticket");
        await InsertTicketAsync(_tenantId, _tenantCustomerId, "tenant-b-ticket");
        using var requestScope = _provider.CreateScope();
        var services = requestScope.ServiceProvider;
        var currentTenant = services.GetRequiredService<ICurrentTenant>();
        currentTenant.Id.Should().BeNull();
        var context = new DefaultHttpContext { RequestServices = services };
        context.Request.Path = "/api/ticket/all";
        context.Request.Headers["X-Tenant-Id"] = _tenantId.ToString();

        // The production resolver graph is resolved from DI; its directory read must not construct
        // the request-scoped business DbContext before the tenant frame exists.
        var resolver = services.GetRequiredService<ITenantResolver>();
        string? selectedConnection = null;
        List<string>? selectedTitles = null;
        var middleware = new MultiTenancyMiddleware(async _ =>
        {
            currentTenant.Id.Should().Be(_tenantId.ToString());
            currentTenant.Tenant!.ConnectionString.Should().Be(_tenantConnection);
            var db = services.GetRequiredService<HelpdeskDbContext>();
            selectedConnection = db.Database.GetDbConnection().ConnectionString;
            selectedTitles = (await services.GetRequiredService<ICrestRepositoryBase<Ticket, Guid>>()
                .GetListAsync()).Select(ticket => ticket.Title).ToList();
        }, NullLogger<MultiTenancyMiddleware>.Instance);

        await middleware.InvokeAsync(context, currentTenant, resolver);

        currentTenant.Id.Should().BeNull();
        selectedTitles.Should().Equal(new[] { "tenant-b-ticket" },
            "the real header resolver and middleware must not expose the host schema to tenant B; "
            + "selected connection was " + selectedConnection);
        selectedConnection.Should().Be(_tenantConnection);
    }

    [Fact]
    public async Task H04_caller_tenant_context_is_restored_after_the_change_scope()
    {
        using var scope = _provider.CreateScope();
        var currentTenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();

        using (await currentTenant.ChangeAsync(_tenantId.ToString()))
        {
            currentTenant.Id.Should().Be(_tenantId.ToString());
            var db = scope.ServiceProvider.GetRequiredService<HelpdeskDbContext>();
            db.Database.GetDbConnection().ConnectionString.Should().Contain("tenant_",
                "service, provider and unit of work must observe the same tenant-selected connection");
        }

        currentTenant.Id.Should().BeNull(
            "the change scope restores the caller's tenant frame instead of leaking it");
    }

    [Fact]
    public async Task H07_committed_frame_persists_and_rolled_back_frame_leaves_no_rows()
    {
        await InsertTicketAsync(_tenantId, _tenantCustomerId, "committed");
        (await CountTicketsAsync(_tenantConnection)).Should().Be(1);

        using var scope = _provider.CreateScope();
        var currentTenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
        using (await currentTenant.ChangeAsync(_tenantId.ToString()))
        {
            var manager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
            var repository = scope.ServiceProvider.GetRequiredService<ICrestRepositoryBase<Ticket, Guid>>();

            await Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await manager.ExecuteAsync<bool>(async ct =>
                {
                    await repository.InsertAsync(
                        new Ticket(Guid.NewGuid(), "rolled back", "description",
                            TicketPriority.Low, TicketType.Incident, _tenantCustomerId), ct);
                    throw new InvalidOperationException("business failure after the write");
                }));
        }

        (await CountTicketsAsync(_tenantConnection)).Should().Be(1,
            "the unique kernel must roll back the tenant-selected transaction");
        (await CountTicketsAsync(_hostConnection)).Should().Be(0,
            "a tenant write must never leak into the host database");
    }

    [Fact]
    public async Task Duplicate_target_reservation_is_enforced_by_the_database_and_leaves_tenant_unchanged()
    {
        var duplicateSchema = "duplicate_" + Guid.NewGuid().ToString("N")[..10];
        CreateSchema(_baseConnection, duplicateSchema);
        var duplicateConnection = _baseConnection + ";Search Path=" + duplicateSchema;
        try
        {
            await using (var scope = _provider.CreateAsyncScope())
            {
                var repository = scope.ServiceProvider.GetRequiredService<CrestCreates.Domain.Repositories.Permission.ITenantRepository>();
                var duplicate = new Tenant(Guid.NewGuid(), "tenant-c")
                {
                    IsActive = true,
                    LifecycleState = TenantLifecycleState.Active,
                };
                duplicate.SetDefaultConnectionString(duplicateConnection);
                await repository.InsertAsync(duplicate);
            }

            await using (var scope = _provider.CreateAsyncScope())
            {
                var repository = scope.ServiceProvider.GetRequiredService<CrestCreates.Domain.Repositories.Permission.ITenantRepository>();
                var tenant = await repository.FindByIdAsync(_tenantId);
                tenant!.SetDefaultConnectionString(duplicateConnection);
                var action = async () => await repository.UpdateAsync(tenant);
                await action.Should().ThrowAsync<DbUpdateException>();
            }

            await using var verification = _provider.CreateAsyncScope();
            var unchanged = await verification.ServiceProvider.GetRequiredService<CrestCreates.Domain.Repositories.Permission.ITenantRepository>()
                .FindByIdAsync(_tenantId);
            unchanged!.GetDefaultConnectionString().Should().Be(_tenantConnection);
            unchanged.Id.Should().Be(_tenantId);
        }
        finally
        {
            await using var connection = new NpgsqlConnection(_baseConnection);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = $"DROP SCHEMA IF EXISTS \"{duplicateSchema}\" CASCADE;";
            await command.ExecuteNonQueryAsync();
        }
    }

    [Fact]
    public async Task Reenable_cannot_write_grants_before_reserving_an_inactive_tenants_target()
    {
        var schema = "conflict_" + Guid.NewGuid().ToString("N")[..10];
        var candidateSchema = "candidate_" + Guid.NewGuid().ToString("N")[..10];
        var connection = _baseConnection + ";Search Path=" + schema;
        var candidateConnection = _baseConnection + ";Search Path=" + candidateSchema;
        var tenantId = Guid.NewGuid();
        CreateSchema(_baseConnection, schema);
        CreateSchema(_baseConnection, candidateSchema);
        try
        {
            await using (var migrationDb = new HelpdeskTenantDbContext(TenantOptionsFor(connection)))
            {
                await migrationDb.Database.MigrateAsync();
            }

            await using (var scope = _provider.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<HelpdeskDbContext>();
                var repository = scope.ServiceProvider.GetRequiredService<CrestCreates.Domain.Repositories.Permission.ITenantRepository>();
                var inactive = new Tenant(Guid.NewGuid(), "inactive-owner")
                {
                    IsActive = false,
                    LifecycleState = TenantLifecycleState.Active,
                };
                inactive.SetDefaultConnectionString(connection);
                await repository.InsertAsync(inactive);

                var tenant = new Tenant(tenantId, "reactivation-conflict")
                {
                    IsActive = true,
                    LifecycleState = TenantLifecycleState.Active,
                };
                tenant.SetDefaultConnectionString(candidateConnection);
                await repository.InsertAsync(tenant);
                tenant.MarkInitializationSucceeded();
                await db.SaveChangesAsync();
                await scope.ServiceProvider.GetRequiredService<ITenantManager>()
                    .SetActiveAsync(tenant.Name, false);

                var persistedConnection = await db.TenantConnectionStrings.SingleAsync(item =>
                    item.TenantId == tenantId && item.Name == TenantConnectionString.DefaultName);
                persistedConnection.SetValue(connection);
                await db.SaveChangesAsync();
            }

            await using (var scope = _provider.CreateAsyncScope())
            {
                var action = async () => await scope.ServiceProvider.GetRequiredService<ITenantManager>()
                    .SetActiveAsync("reactivation-conflict", true);
                await action.Should().ThrowAsync<InvalidOperationException>()
                    .WithMessage("*shares a database target*");
            }

            await using var verification = new HelpdeskDbContext(OptionsFor(_hostConnection));
            (await verification.SettingValues.AnyAsync(value =>
                value.Name == HelpdeskPermissionDefaults.BuildPortalStateKey(tenantId))).Should().BeFalse();
        }
        finally
        {
            await DropSchemaAsync(_baseConnection, schema);
            await DropSchemaAsync(_baseConnection, candidateSchema);
        }
    }

    [Fact]
    public async Task Reenable_rejects_a_stale_reservation_before_writing_grants()
    {
        var originalSchema = "original_" + Guid.NewGuid().ToString("N")[..10];
        var changedSchema = "changed_" + Guid.NewGuid().ToString("N")[..10];
        var originalConnection = _baseConnection + ";Search Path=" + originalSchema;
        var changedConnection = _baseConnection + ";Search Path=" + changedSchema;
        var tenantId = Guid.NewGuid();
        CreateSchema(_baseConnection, originalSchema);
        CreateSchema(_baseConnection, changedSchema);
        try
        {
            await using (var migrationDb = new HelpdeskTenantDbContext(TenantOptionsFor(changedConnection)))
            {
                await migrationDb.Database.MigrateAsync();
            }

            await using (var scope = _provider.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<HelpdeskDbContext>();
                var repository = scope.ServiceProvider.GetRequiredService<CrestCreates.Domain.Repositories.Permission.ITenantRepository>();
                var tenant = new Tenant(tenantId, "stale-reactivation")
                {
                    IsActive = true,
                    LifecycleState = TenantLifecycleState.Active,
                };
                tenant.SetDefaultConnectionString(originalConnection);
                await repository.InsertAsync(tenant);
                tenant.MarkInitializationSucceeded();
                await db.SaveChangesAsync();
                await scope.ServiceProvider.GetRequiredService<ITenantManager>()
                    .SetActiveAsync(tenant.Name, false);

                var connection = await db.TenantConnectionStrings.SingleAsync(item =>
                    item.TenantId == tenantId && item.Name == TenantConnectionString.DefaultName);
                connection.SetValue(changedConnection);
                await db.SaveChangesAsync();
            }

            await using (var scope = _provider.CreateAsyncScope())
            {
                var action = async () => await scope.ServiceProvider.GetRequiredService<ITenantManager>()
                    .SetActiveAsync("stale-reactivation", true);
                await action.Should().ThrowAsync<InvalidOperationException>()
                    .WithMessage("*no longer matches its reservation*");
            }

            await using var verification = new HelpdeskDbContext(OptionsFor(_hostConnection));
            (await verification.SettingValues.AnyAsync(value =>
                value.Name == HelpdeskPermissionDefaults.BuildPortalStateKey(tenantId))).Should().BeFalse();
        }
        finally
        {
            await DropSchemaAsync(_baseConnection, originalSchema);
            await DropSchemaAsync(_baseConnection, changedSchema);
        }
    }

    [Fact]
    public async Task Tenant_without_connection_can_be_deactivated_and_keeps_its_target_reservation()
    {
        var schema = "deactivate_" + Guid.NewGuid().ToString("N")[..10];
        var connection = _baseConnection + ";Search Path=" + schema;
        var tenantId = Guid.NewGuid();
        CreateSchema(_baseConnection, schema);
        try
        {
            await using (var scope = _provider.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<HelpdeskDbContext>();
                var tenant = new Tenant(tenantId, "deactivated-tenant")
                {
                    IsActive = true,
                    LifecycleState = TenantLifecycleState.Active,
                };
                tenant.SetDefaultConnectionString(connection);
                await scope.ServiceProvider.GetRequiredService<CrestCreates.Domain.Repositories.Permission.ITenantRepository>()
                    .InsertAsync(tenant);
                tenant.SetDefaultConnectionString(null);
                await db.SaveChangesAsync();
                await scope.ServiceProvider.GetRequiredService<ITenantManager>()
                    .SetActiveAsync(tenant.Name, false);
            }

            await using (var verification = _provider.CreateAsyncScope())
            {
                var verificationDb = verification.ServiceProvider.GetRequiredService<HelpdeskDbContext>();
                var disabled = await verificationDb.Tenants.IgnoreQueryFilters().SingleAsync(item => item.Id == tenantId);
                disabled.IsActive.Should().BeFalse();
                disabled.GetDefaultConnectionString().Should().BeNull();
                verificationDb.Entry(disabled).Property<string>("DatabaseTargetKey").CurrentValue
                    .Should().NotBeNullOrEmpty();
            }

            await using (var scope = _provider.CreateAsyncScope())
            {
                var repository = scope.ServiceProvider.GetRequiredService<CrestCreates.Domain.Repositories.Permission.ITenantRepository>();
                var duplicate = new Tenant(Guid.NewGuid(), "tenant-c")
                {
                    IsActive = true,
                    LifecycleState = TenantLifecycleState.Active,
                };
                duplicate.SetDefaultConnectionString(connection);
                var action = async () => await repository.InsertAsync(duplicate);
                await action.Should().ThrowAsync<DbUpdateException>();
            }
        }
        finally
        {
            await DropSchemaAsync(_baseConnection, schema);
        }
    }

    [Fact]
    public async Task Case_folded_schema_alias_shares_one_managed_target_reservation()
    {
        await using var scope = _provider.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<CrestCreates.Domain.Repositories.Permission.ITenantRepository>();
        var duplicate = new Tenant(Guid.NewGuid(), "alias-tenant")
        {
            IsActive = true,
            LifecycleState = TenantLifecycleState.Active,
        };
        duplicate.SetDefaultConnectionString(_baseConnection + ";Search Path=" + _tenantSchema.ToUpperInvariant());
        var action = async () => await repository.InsertAsync(duplicate);
        await action.Should().ThrowAsync<DbUpdateException>();
    }

    [Fact]
    public async Task Disabled_tenant_connection_change_cannot_claim_another_tenants_target()
    {
        var disabledId = Guid.NewGuid();
        await using (var scope = _provider.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HelpdeskDbContext>();
            db.Tenants.Add(new Tenant(disabledId, "disabled-target-change")
            {
                IsActive = false,
                LifecycleState = TenantLifecycleState.Active,
            });
            await db.SaveChangesAsync();
        }

        await using (var scope = _provider.CreateAsyncScope())
        {
            var repository = scope.ServiceProvider.GetRequiredService<CrestCreates.Domain.Repositories.Permission.ITenantRepository>();
            var db = scope.ServiceProvider.GetRequiredService<HelpdeskDbContext>();
            var tenant = await repository.FindByIdAsync(disabledId);
            tenant!.SetDefaultConnectionString(_tenantConnection);
            var action = async () => await repository.UpdateAsync(tenant);
            await action.Should().ThrowAsync<DbUpdateException>();
            db.ChangeTracker.Clear();
        }
    }

    private async Task InsertTicketAsync(Guid tenantId, Guid customerId, string title)
    {
        using var scope = _provider.CreateScope();
        var currentTenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
        using (await currentTenant.ChangeAsync(tenantId.ToString()))
        {
            var manager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
            var repository = scope.ServiceProvider.GetRequiredService<ICrestRepositoryBase<Ticket, Guid>>();
            await manager.ExecuteAsync(async ct =>
            {
                currentTenant.Id.Should().Be(tenantId.ToString());
                await repository.InsertAsync(
                    new Ticket(Guid.NewGuid(), title, "description", TicketPriority.Low, TicketType.Incident, customerId),
                    ct);
                return true;
            });
        }

        currentTenant.Id.Should().BeNull();
    }

    private async Task<List<string>> ReadTitlesAsync(Guid tenantId)
    {
        using var scope = _provider.CreateScope();
        var currentTenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
        using (await currentTenant.ChangeAsync(tenantId.ToString()))
        {
            var repository = scope.ServiceProvider.GetRequiredService<ICrestRepositoryBase<Ticket, Guid>>();
            return (await repository.GetListAsync()).Select(ticket => ticket.Title).ToList();
        }
    }

    private async Task<string> ConnectionForTenantAsync(Guid tenantId)
    {
        using var scope = _provider.CreateScope();
        var currentTenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
        using (await currentTenant.ChangeAsync(tenantId.ToString()))
        {
            var db = scope.ServiceProvider.GetRequiredService<HelpdeskDbContext>();
            return db.Database.GetDbConnection().ConnectionString;
        }
    }

    private static async Task<int> CountTicketsAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """SELECT COUNT(*) FROM "Tickets";""";
        return Convert.ToInt32(await command.ExecuteScalarAsync());
    }

    private static void CreateSchema(string connectionString, string schema)
    {
        using var connection = new NpgsqlConnection(connectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"""CREATE SCHEMA IF NOT EXISTS "{schema}";""";
        command.ExecuteNonQuery();
    }

    private static async Task DropSchemaAsync(string connectionString, string schema)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"DROP SCHEMA IF EXISTS \"{schema}\" CASCADE;";
        await command.ExecuteNonQueryAsync();
    }

    private static DbContextOptions<HelpdeskDbContext> OptionsFor(string connectionString)
        => new DbContextOptionsBuilder<HelpdeskDbContext>()
            .UseNpgsql(connectionString)
            .Options;

    private static DbContextOptions<HelpdeskTenantDbContext> TenantOptionsFor(string connectionString)
        => new DbContextOptionsBuilder<HelpdeskTenantDbContext>()
            .UseNpgsql(connectionString)
            .Options;

    private sealed class NoOpDomainEventPublisher : IDomainEventPublisher
    {
        public Task PublishAsync(IDomainEvent domainEvent, CancellationToken cancellationToken = default)
            => Task.CompletedTask;

        public Task PublishAsync<TEvent>(TEvent domainEvent, CancellationToken cancellationToken = default)
            where TEvent : IDomainEvent
            => Task.CompletedTask;
    }
}
