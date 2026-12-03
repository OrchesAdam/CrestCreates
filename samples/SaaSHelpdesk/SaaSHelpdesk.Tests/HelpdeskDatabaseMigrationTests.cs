using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CrestCreates.Domain.Permission;
using CrestCreates.TestServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using SaaSHelpdesk.EntityFrameworkCore;

namespace SaaSHelpdesk.Tests;

public sealed class HelpdeskDatabaseMigrationTests : IAsyncLifetime
{
    private readonly string _serverConnection =
        ExternalTestServices.RequiredConnectionString("CREST_HELPDESK_TEST_PG_CONNECTION", "PostgreSQL 16");
    private string _baseConnection = null!;
    private string _schema = null!;
    private string _connection = null!;

    public async Task InitializeAsync()
    {
        _baseConnection = await ExternalTestServices.CreateIsolatedDatabaseAsync(_serverConnection, "helpdesk_migration");
        _schema = "migration_" + Guid.NewGuid().ToString("N")[..10];
        await using var connection = new NpgsqlConnection(_baseConnection);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"CREATE SCHEMA \"{_schema}\"";
        await command.ExecuteNonQueryAsync();
        _connection = $"{_baseConnection};Search Path={_schema}";
    }

    public async Task DisposeAsync()
    {
        await ExternalTestServices.DropDatabaseAsync(_serverConnection, ExternalTestServices.DatabaseName(_baseConnection));
    }

    [Fact]
    public async Task Fresh_tenant_database_is_created_by_the_formal_migration_chain()
    {
        await using var db = CreateContext();
        await db.ApplyAsync(db);
        await db.Database.MigrateAsync();

        (await db.Database.GetPendingMigrationsAsync()).Should().BeEmpty();
        var columns = await ColumnNamesAsync("Tenants");
        columns.Should().Contain("DatabaseTargetKey");
        (await TableExistsAsync("Permissions")).Should().BeFalse("the legacy mirror table is retired");
        (await TableExistsAsync("PermissionGrants")).Should().BeTrue();
        (await ColumnNamesAsync("PermissionGrants")).Should().Contain("ExpiresAt");
        (await TableExistsAsync("ResourceAclEntries")).Should().BeTrue();
    }

    [Fact]
    public async Task Unreachable_tenant_targets_are_recorded_as_backfill_failures()
    {
        await using (var db = CreateContext())
        {
            await db.ApplyAsync(db);
            await db.Database.MigrateAsync();
            var tenant = new Tenant(Guid.NewGuid(), "offline")
            {
                IsActive = true,
                LifecycleState = TenantLifecycleState.Active,
            };
            tenant.SetDefaultConnectionString(
                "Host=127.0.0.1;Port=1;Database=offline;Username=postgres;Password=postgres;SearchPath=offline");
            db.Tenants.Add(tenant);
            await db.SaveChangesAsync();
        }

        await using var upgrade = CreateContext();
        var action = async () => await new HelpdeskTenantTargetBackfill(upgrade, new ConfigurationBuilder().Build()).BackfillAsync();
        await action.Should().ThrowAsync<InvalidOperationException>().WithMessage("*active tenant database target*");
    }

    [Fact]
    public async Task Partial_schema_is_not_baselined_and_the_full_initial_migration_remains_required()
    {
        await using (var db = CreateContext())
        {
            await db.Database.GetService<IRelationalDatabaseCreator>().CreateTablesAsync();
            await db.Database.ExecuteSqlRawAsync("""
                DROP TABLE IF EXISTS "__EFMigrationsHistory";
                DROP TABLE "TicketMessages" CASCADE;
                """);
        }

        await using (var db = CreateContext())
        {
            await db.ApplyAsync(db);
            (await db.Database.GetAppliedMigrationsAsync()).Should().BeEmpty();
            await Assert.ThrowsAnyAsync<Exception>(() => db.Database.MigrateAsync());
        }
    }

    [Fact]
    public async Task Existing_non_unique_target_index_is_rejected_before_migration()
    {
        await using (var db = CreateContext())
        {
            await db.Database.GetService<IRelationalDatabaseCreator>().CreateTablesAsync();
            await db.Database.ExecuteSqlRawAsync("""
                DROP INDEX "IX_Tenants_DatabaseTargetKey";
                CREATE INDEX "IX_Tenants_DatabaseTargetKey" ON "Tenants" ("DatabaseTargetKey");
                DROP TABLE IF EXISTS "__EFMigrationsHistory";
                """);
        }

        await using var upgrade = CreateContext();
        var action = async () => await upgrade.ApplyAsync(upgrade);

        await action.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*non-canonical Tenants.DatabaseTargetKey index*");
    }

    [Fact]
    public async Task Missing_required_column_is_not_baselined()
    {
        await using (var db = CreateContext())
        {
            await db.Database.GetService<IRelationalDatabaseCreator>().CreateTablesAsync();
            await db.Database.ExecuteSqlRawAsync("""
                ALTER TABLE "Tickets" DROP COLUMN "Title";
                DROP TABLE IF EXISTS "__EFMigrationsHistory";
                """);
        }

        await using (var db = CreateContext())
        {
            await db.ApplyAsync(db);
            (await db.Database.GetAppliedMigrationsAsync()).Should().BeEmpty();
            await Assert.ThrowsAnyAsync<Exception>(() => db.Database.MigrateAsync());
        }
    }

    [Theory]
    [InlineData("IX_Customers_TenantId_Email")]
    [InlineData("IX_TenantInitializationRecords_TenantId_AttemptNo")]
    public async Task Missing_required_unique_index_is_not_baselined(string indexName)
    {
        await using (var db = CreateContext())
        {
            await db.Database.GetService<IRelationalDatabaseCreator>().CreateTablesAsync();
            await using var connection = new NpgsqlConnection(_connection);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            using var quoter = new NpgsqlCommandBuilder();
            command.CommandText = $"DROP INDEX {quoter.QuoteIdentifier(indexName)}; DROP TABLE IF EXISTS \"__EFMigrationsHistory\";";
            await command.ExecuteNonQueryAsync();
        }

        await using (var db = CreateContext())
        {
            await db.ApplyAsync(db);
            (await db.Database.GetAppliedMigrationsAsync()).Should().BeEmpty();
            await Assert.ThrowsAnyAsync<Exception>(() => db.Database.MigrateAsync());
        }
    }

    [Fact]
    public async Task Expression_based_unique_index_with_a_required_name_is_not_baselined()
    {
        await using (var db = CreateContext())
        {
            await db.Database.GetService<IRelationalDatabaseCreator>().CreateTablesAsync();
            await db.Database.ExecuteSqlRawAsync("""
                DROP INDEX "IX_Customers_TenantId_Email";
                CREATE UNIQUE INDEX "IX_Customers_TenantId_Email" ON "Customers" (lower("Email"));
                DROP TABLE IF EXISTS "__EFMigrationsHistory";
                """);
        }

        await using (var db = CreateContext())
        {
            await db.ApplyAsync(db);
            (await db.Database.GetAppliedMigrationsAsync()).Should().BeEmpty();
            await Assert.ThrowsAnyAsync<Exception>(() => db.Database.MigrateAsync());
        }
    }

    [Fact]
    public async Task Unrelated_expression_unique_index_does_not_block_baselining()
    {
        await using (var db = CreateContext())
        {
            await db.Database.GetService<IRelationalDatabaseCreator>().CreateTablesAsync();
            await db.Database.ExecuteSqlRawAsync("""
                CREATE UNIQUE INDEX "IX_Customers_lower_Email" ON "Customers" (lower("Email"));
                DROP TABLE IF EXISTS "__EFMigrationsHistory";
                """);
        }

        await using (var db = CreateContext())
        {
            await db.ApplyAsync(db);
            await db.Database.MigrateAsync();
            (await db.Database.GetAppliedMigrationsAsync()).Should().HaveCount(5);
        }
    }

    [Fact]
    public async Task Current_model_without_history_is_baselined_without_reapplying_the_target_column()
    {
        await using (var db = CreateContext())
        {
            await db.Database.GetService<IRelationalDatabaseCreator>().CreateTablesAsync();
            await db.Database.ExecuteSqlRawAsync("DROP TABLE IF EXISTS \"__EFMigrationsHistory\";");
        }

        await using (var db = CreateContext())
        {
            await db.ApplyAsync(db);
            await db.Database.MigrateAsync();
        }

        await using var verification = CreateContext();
        (await verification.Database.GetPendingMigrationsAsync()).Should().BeEmpty();
        (await verification.Database.GetAppliedMigrationsAsync()).Should().HaveCount(5);
    }

    [Fact]
    public async Task Existing_target_reservation_is_not_silently_replaced_during_backfill()
    {
        await using (var db = CreateContext())
        {
            await db.ApplyAsync(db);
            await db.Database.MigrateAsync();
            var tenant = new Tenant(Guid.NewGuid(), "stale-reservation")
            {
                IsActive = true,
                LifecycleState = TenantLifecycleState.Active,
            };
            tenant.SetDefaultConnectionString(_connection);
            db.Tenants.Add(tenant);
            db.Entry(tenant).Property<string>("DatabaseTargetKey").CurrentValue = "stale-target";
            await db.SaveChangesAsync();
        }

        await using var upgrade = CreateContext();
        var action = async () => await new HelpdeskTenantTargetBackfill(
            upgrade, new ConfigurationBuilder().Build()).BackfillAsync();

        await action.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*no longer matches its reservation*");
        await using var verification = CreateContext();
        (await verification.Tenants.IgnoreQueryFilters()
            .Select(item => EF.Property<string>(item, "DatabaseTargetKey"))
            .SingleAsync()).Should().Be("stale-target");
    }

    [Fact]
    public async Task Current_model_with_empty_history_is_baselined_without_reapplying_the_target_column()
    {
        await using (var db = CreateContext())
        {
            await db.Database.GetService<IRelationalDatabaseCreator>().CreateTablesAsync();
            await db.Database.ExecuteSqlRawAsync("""
                CREATE TABLE IF NOT EXISTS "__EFMigrationsHistory" (
                    "MigrationId" character varying(150) NOT NULL,
                    "ProductVersion" character varying(64) NOT NULL,
                    CONSTRAINT "PK___EFMigrationsHistory" PRIMARY KEY ("MigrationId")
                );
                """);
        }

        await using (var db = CreateContext())
        {
            await db.ApplyAsync(db);
            await db.Database.MigrateAsync();
        }

        await using var verification = CreateContext();
        (await verification.Database.GetPendingMigrationsAsync()).Should().BeEmpty();
        (await verification.Database.GetAppliedMigrationsAsync()).Should().HaveCount(5);
    }

    [Fact]
    public async Task Legacy_tenant_database_is_baselined_and_upgraded_without_recreating_tables()
    {
        await using (var db = CreateContext())
        {
            await db.Database.GetService<IRelationalDatabaseCreator>()
                .CreateTablesAsync();
            db.Tenants.Add(new Tenant(Guid.NewGuid(), "legacy")
            {
                IsActive = true,
                LifecycleState = TenantLifecycleState.Active,
            });
            await db.SaveChangesAsync();
            await db.Database.ExecuteSqlRawAsync("""
                DROP INDEX "IX_Tenants_DatabaseTargetKey";
                ALTER TABLE "Tenants" DROP COLUMN "DatabaseTargetKey";
                DROP TABLE IF EXISTS "__EFMigrationsHistory";
                """);
        }

        await using (var db = CreateContext())
        {
            await db.ApplyAsync(db);
            await db.Database.MigrateAsync();
            var tenant = await db.Tenants.IgnoreQueryFilters().SingleAsync();
            db.TenantConnectionStrings.Add(new TenantConnectionString(
                Guid.NewGuid(), tenant.Id, TenantConnectionString.DefaultName, _connection));
            await db.SaveChangesAsync();
            await new HelpdeskTenantTargetBackfill(db, new ConfigurationBuilder().Build()).BackfillAsync();
        }

        await using var verification = CreateContext();
        (await verification.Database.GetPendingMigrationsAsync()).Should().BeEmpty();
        (await verification.Database.GetAppliedMigrationsAsync()).Should().Equal(
            "20261127084112_InitialCreate",
            "20261127084240_AddTenantDatabaseTargetKey",
            "20261202071909_AddPermissionGrantExpiresAt",
            "20261202081002_RemoveLegacyPermissionsTable",
            "20261203041102_AddResourceAclEntries");
        var key = await verification.Tenants.IgnoreQueryFilters()
            .Select(tenant => EF.Property<string>(tenant, "DatabaseTargetKey"))
            .SingleAsync();
        key.Should().EndWith($"|{_schema}");
    }

    [Fact]
    public async Task Host_database_target_is_rejected_before_the_backfill_saves_a_reservation()
    {
        await using (var db = CreateContext())
        {
            await db.ApplyAsync(db);
            await db.Database.MigrateAsync();
            var hostTargetTenant = new Tenant(Guid.NewGuid(), "host-target")
            {
                IsActive = true,
                LifecycleState = TenantLifecycleState.Active,
            };
            hostTargetTenant.SetDefaultConnectionString(_connection);
            db.Tenants.Add(hostTargetTenant);
            await db.SaveChangesAsync();
        }

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Default"] = _connection,
        }).Build();
        await using var upgrade = CreateContext();
        var action = async () => await new HelpdeskTenantTargetBackfill(upgrade, configuration).BackfillAsync();

        await action.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*shares a database target with the host database*");
        await using var verification = CreateContext();
        (await verification.Tenants.IgnoreQueryFilters()
            .Select(tenant => EF.Property<string>(tenant, "DatabaseTargetKey"))
            .ToListAsync()).Should().OnlyContain(key => key == null);
    }

    [Fact]
    public async Task Duplicate_legacy_targets_fail_before_any_backfill_is_saved()
    {
        await using (var db = CreateContext())
        {
            await db.Database.GetService<IRelationalDatabaseCreator>()
                .CreateTablesAsync();
            var tenants = new[]
            {
                new Tenant(Guid.NewGuid(), "legacy-a") { IsActive = true, LifecycleState = TenantLifecycleState.Active },
                new Tenant(Guid.NewGuid(), "legacy-b") { IsActive = true, LifecycleState = TenantLifecycleState.Active },
            };
            db.Tenants.AddRange(tenants);
            await db.SaveChangesAsync();
            await db.Database.ExecuteSqlRawAsync("""
                DROP INDEX "IX_Tenants_DatabaseTargetKey";
                ALTER TABLE "Tenants" DROP COLUMN "DatabaseTargetKey";
                DROP TABLE IF EXISTS "__EFMigrationsHistory";
                """);
            foreach (var tenant in tenants)
            {
                db.TenantConnectionStrings.Add(new TenantConnectionString(
                    Guid.NewGuid(), tenant.Id, TenantConnectionString.DefaultName, _connection));
            }

            await db.SaveChangesAsync();
        }

        await using var upgrade = CreateContext();
        await upgrade.ApplyAsync(upgrade);
        await upgrade.Database.MigrateAsync();
        var action = async () => await new HelpdeskTenantTargetBackfill(upgrade, new ConfigurationBuilder().Build()).BackfillAsync();
        await action.Should().ThrowAsync<InvalidOperationException>().WithMessage("*shares a database target*");

        await using var verification = CreateContext();
        (await verification.Tenants.IgnoreQueryFilters()
            .Select(tenant => EF.Property<string>(tenant, "DatabaseTargetKey"))
            .ToListAsync()).Should().OnlyContain(key => key == null);
    }

    private HelpdeskDbContext CreateContext() => new(
        new DbContextOptionsBuilder<HelpdeskDbContext>().UseNpgsql(_connection).Options);

    private async Task<List<string>> ColumnNamesAsync(string table)
    {
        await using var connection = new NpgsqlConnection(_connection);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT column_name FROM information_schema.columns WHERE table_schema = @schema AND table_name = @table";
        command.Parameters.AddWithValue("schema", _schema);
        command.Parameters.AddWithValue("table", table);
        await using var reader = await command.ExecuteReaderAsync();
        var names = new List<string>();
        while (await reader.ReadAsync())
        {
            names.Add(reader.GetString(0));
        }

        return names;
    }

    private async Task<bool> TableExistsAsync(string table)
    {
        await using var connection = new NpgsqlConnection(_connection);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT to_regclass(@name) IS NOT NULL";
        command.Parameters.AddWithValue("name", $"\"{table}\"");
        return Convert.ToBoolean(await command.ExecuteScalarAsync());
    }
}
