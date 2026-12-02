using CrestCreates.Core.Abstractions.Identity;
using CrestCreates.Data.EFCore.DbContexts;
using CrestCreates.Data.EFCore.Repositories;
using CrestCreates.Domain.DataFilter;
using CrestCreates.Domain.Permission;
using CrestCreates.Domain.Repositories.Permission;
using CrestCreates.Domain.Settings;
using CrestCreates.Domain.Shared.Permissions;
using CrestCreates.Domain.Shared.Settings;
using CrestCreates.MultiTenancy.Abstract;
using CrestCreates.TestServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Moq;
using Npgsql;
using SaaSHelpdesk.Domain.Shared.Permissions;
using SaaSHelpdesk.EntityFrameworkCore;

namespace SaaSHelpdesk.Tests;

/// <summary>
/// S5 seeding provenance regressions. Each test owns an isolated PostgreSQL schema and exercises
/// the same per-database reconciliation the host seeder and the tenant seeder/upgrade share:
/// provision issues every default once, upgrade never restores a grant whose provenance record
/// shows it was already issued, and pre-provenance legacy rows are migrated only when they survive.
/// These are sequential re-run (idempotency) assertions, not concurrent-safety claims.
/// </summary>
public sealed class SeedingProvenanceAcceptanceTests
{
    private readonly string _serverConnection =
        ExternalTestServices.RequiredConnectionString("CREST_HELPDESK_TEST_PG_CONNECTION", "PostgreSQL 16");

    [Fact]
    public async Task Fresh_provision_issues_all_portal_defaults_and_records_them()
    {
        var (connection, schema) = await CreateSchemaAsync();
        try
        {
            var tenantId = Guid.NewGuid();
            await using var db = new HelpdeskDbContext(OptionsFor(connection));
            await db.Database.GetService<IRelationalDatabaseCreator>().CreateTablesAsync();
            var repository = CreateRepository(db);

            (await HelpdeskPermissionDefaults.EnsurePortalGrantsAsync(
                db, repository, tenantId, CancellationToken.None)).Should().BeTrue();

            var grants = await PortalGrantsAsync(db, tenantId);
            grants.Select(grant => grant.PermissionName).Should().BeEquivalentTo(new[]
            {
                HelpdeskPermissions.CustomerPortal.Create,
                HelpdeskPermissions.CustomerPortal.Search,
            });
            (await ProvenanceValueAsync(db, tenantId, HelpdeskPermissions.CustomerPortal.Create))
                .Should().Be(HelpdeskPermissionDefaults.IssuedProvenanceValue);
            (await ProvenanceValueAsync(db, tenantId, HelpdeskPermissions.CustomerPortal.Search))
                .Should().Be(HelpdeskPermissionDefaults.IssuedProvenanceValue);

            (await HelpdeskPermissionDefaults.EnsurePortalGrantsAsync(
                db, repository, tenantId, CancellationToken.None)).Should().BeFalse();
            (await PortalGrantsAsync(db, tenantId)).Should().HaveCount(2);
        }
        finally
        {
            await DropSchemaAsync(connection, schema);
        }
    }

    [Fact]
    public async Task Upgrade_does_not_restore_a_revoked_portal_grant()
    {
        var (connection, schema) = await CreateSchemaAsync();
        try
        {
            var tenantId = Guid.NewGuid();
            await using var db = new HelpdeskDbContext(OptionsFor(connection));
            await db.Database.GetService<IRelationalDatabaseCreator>().CreateTablesAsync();
            var repository = CreateRepository(db);
            await HelpdeskPermissionDefaults.EnsurePortalGrantsAsync(
                db, repository, tenantId, CancellationToken.None);

            var revoked = await db.PermissionGrants.SingleAsync(grant =>
                grant.PermissionName == HelpdeskPermissions.CustomerPortal.Search &&
                grant.TenantId == tenantId.ToString());
            db.PermissionGrants.Remove(revoked);
            await db.SaveChangesAsync();
            await RemoveStateKeyAsync(db, tenantId);

            await HelpdeskPermissionDefaults.EnsurePortalGrantsAsync(
                db, repository, tenantId, CancellationToken.None);

            var grants = await PortalGrantsAsync(db, tenantId);
            grants.Should().NotContain(grant => grant.PermissionName == HelpdeskPermissions.CustomerPortal.Search);
            grants.Should().Contain(grant => grant.PermissionName == HelpdeskPermissions.CustomerPortal.Create);
            (await ProvenanceValueAsync(db, tenantId, HelpdeskPermissions.CustomerPortal.Search))
                .Should().Be(HelpdeskPermissionDefaults.IssuedProvenanceValue);

            await RemoveStateKeyAsync(db, tenantId);
            await HelpdeskPermissionDefaults.EnsurePortalGrantsAsync(
                db, repository, tenantId, CancellationToken.None);
            (await PortalGrantsAsync(db, tenantId)).Should().ContainSingle(grant =>
                grant.PermissionName == HelpdeskPermissions.CustomerPortal.Create);
        }
        finally
        {
            await DropSchemaAsync(connection, schema);
        }
    }

    [Fact]
    public async Task Legacy_global_upgrade_migrates_only_the_surviving_grants()
    {
        var (connection, schema) = await CreateSchemaAsync();
        try
        {
            var tenantId = Guid.NewGuid();
            await using var db = new HelpdeskDbContext(OptionsFor(connection));
            await db.Database.GetService<IRelationalDatabaseCreator>().CreateTablesAsync();
            db.PermissionGrants.Add(new PermissionGrant(
                Guid.NewGuid(), new PermissionName(HelpdeskPermissions.CustomerPortal.Search),
                SubjectRef.ForProviderRole(
                    ProviderRoleKey.Parse(HelpdeskPermissions.CustomerPortal.ApiKeyGrantRoleName)),
                PermissionGrantScope.Global));
            await db.SaveChangesAsync();
            var repository = CreateRepository(db);

            await HelpdeskPermissionDefaults.EnsurePortalGrantsAsync(
                db, repository, tenantId, CancellationToken.None);

            var grants = await PortalGrantsAsync(db, tenantId);
            grants.Should().ContainSingle(grant =>
                grant.PermissionName == HelpdeskPermissions.CustomerPortal.Search);
            grants.Should().NotContain(grant => grant.PermissionName == HelpdeskPermissions.CustomerPortal.Create);
            (await db.PermissionGrants.AnyAsync(grant =>
                grant.ProviderType == PermissionGrantProviderType.AuthenticationProviderRole &&
                grant.Scope == PermissionGrantScope.Global)).Should().BeFalse();
            (await ProvenanceValueAsync(db, tenantId, HelpdeskPermissions.CustomerPortal.Create))
                .Should().Be(HelpdeskPermissionDefaults.OperatorRemovedProvenanceValue);
            (await ProvenanceValueAsync(db, tenantId, HelpdeskPermissions.CustomerPortal.Search))
                .Should().Be(HelpdeskPermissionDefaults.IssuedProvenanceValue);

            await RemoveStateKeyAsync(db, tenantId);
            await HelpdeskPermissionDefaults.EnsurePortalGrantsAsync(
                db, repository, tenantId, CancellationToken.None);
            (await PortalGrantsAsync(db, tenantId)).Should().ContainSingle(grant =>
                grant.PermissionName == HelpdeskPermissions.CustomerPortal.Search);
        }
        finally
        {
            await DropSchemaAsync(connection, schema);
        }
    }

    [Fact]
    public async Task Legacy_global_row_is_removed_even_when_its_tenant_replacement_exists()
    {
        var (connection, schema) = await CreateSchemaAsync();
        try
        {
            var tenantId = Guid.NewGuid();
            await using var db = new HelpdeskDbContext(OptionsFor(connection));
            await db.Database.GetService<IRelationalDatabaseCreator>().CreateTablesAsync();
            db.PermissionGrants.Add(new PermissionGrant(
                Guid.NewGuid(), new PermissionName(HelpdeskPermissions.CustomerPortal.Search),
                SubjectRef.ForProviderRole(
                    ProviderRoleKey.Parse(HelpdeskPermissions.CustomerPortal.ApiKeyGrantRoleName)),
                PermissionGrantScope.Global));
            db.PermissionGrants.Add(new PermissionGrant(
                Guid.NewGuid(), new PermissionName(HelpdeskPermissions.CustomerPortal.Search),
                SubjectRef.ForProviderRole(
                    ProviderRoleKey.Parse(HelpdeskPermissions.CustomerPortal.ApiKeyGrantRoleName)),
                PermissionGrantScope.Tenant,
                new TenantId(tenantId.ToString())));
            await db.SaveChangesAsync();
            var repository = CreateRepository(db);

            await HelpdeskPermissionDefaults.EnsurePortalGrantsAsync(
                db, repository, tenantId, CancellationToken.None);

            (await db.PermissionGrants.AnyAsync(grant =>
                grant.ProviderType == PermissionGrantProviderType.AuthenticationProviderRole &&
                grant.Scope == PermissionGrantScope.Global)).Should().BeFalse(
                "a legacy global row must not survive beside its tenant replacement");
            (await PortalGrantsAsync(db, tenantId)).Should().ContainSingle(grant =>
                grant.PermissionName == HelpdeskPermissions.CustomerPortal.Search);

            // Revoking the tenant grant must not leave the legacy global row authorizing access.
            var tenantGrant = await db.PermissionGrants.SingleAsync(grant =>
                grant.PermissionName == HelpdeskPermissions.CustomerPortal.Search &&
                grant.Scope == PermissionGrantScope.Tenant);
            db.PermissionGrants.Remove(tenantGrant);
            await db.SaveChangesAsync();
            (await db.PermissionGrants.AnyAsync(grant =>
                grant.PermissionName == HelpdeskPermissions.CustomerPortal.Search)).Should().BeFalse();
        }
        finally
        {
            await DropSchemaAsync(connection, schema);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Host_seeder_distinguishes_fresh_installation_from_legacy_with_no_grants(bool existingInstallation)
    {
        var (connection, schema) = await CreateSchemaAsync();
        try
        {
            await using var db = new HelpdeskDbContext(OptionsFor(connection));
            await db.Database.GetService<IRelationalDatabaseCreator>().CreateTablesAsync();
            var tenant = new Tenant(Guid.NewGuid(), "host");
            var tenantId = tenant.Id.ToString();
            var role = new Role(Guid.NewGuid(), "Administrators", tenantId);
            db.Tenants.Add(tenant);
            db.Roles.Add(role);
            db.SettingValues.Add(new SettingValue(Guid.NewGuid(), HelpdeskPermissionDefaults.InstallationStateKey,
                SettingScope.Global, string.Empty,
                existingInstallation ? HelpdeskPermissionDefaults.ExistingInstallationState : "Fresh", false));
            await db.SaveChangesAsync();
            var seeder = new HelpdeskPermissionSeeder(
                new HelpdeskPermissionDirectory(db), CreateRepository(db), new ConfigurationBuilder().Build());

            await seeder.SeedAsync();
            await seeder.SeedAsync();

            var grants = await db.PermissionGrants.Where(grant => grant.ProviderType == PermissionGrantProviderType.Role
                && grant.TenantId == tenantId).ToListAsync();
            grants.Should().HaveCount(existingInstallation ? 0 : HelpdeskPermissions.AdministratorPermissions.Count);
            var provenanceName = HelpdeskPermissionDefaults.BuildGrantProvenanceName(
                SubjectRef.ForRole(new RoleId(role.Id)), PermissionGrantScope.Tenant,
                new TenantId(tenantId), new PermissionName(HelpdeskPermissions.Tickets.Search));
            (await db.SettingValues.SingleAsync(setting => setting.Name == provenanceName)).Value.Should().Be(
                existingInstallation ? HelpdeskPermissionDefaults.OperatorRemovedProvenanceValue
                    : HelpdeskPermissionDefaults.IssuedProvenanceValue);
            (await PortalGrantsAsync(db, tenant.Id)).Should().HaveCount(2);
        }
        finally
        {
            await DropSchemaAsync(connection, schema);
        }
    }

    [Fact]
    public async Task Administrator_reconcile_does_not_restore_a_revoked_default()
    {
        var (connection, schema) = await CreateSchemaAsync();
        try
        {
            var tenantId = Guid.NewGuid().ToString();
            var tenant = new TenantId(tenantId);
            var roleId = new RoleId(Guid.NewGuid());
            await using var db = new HelpdeskDbContext(OptionsFor(connection));
            await db.Database.GetService<IRelationalDatabaseCreator>().CreateTablesAsync();
            var repository = CreateRepository(db);

            await HelpdeskPermissionDefaults.ReconcileAdministratorGrantsAsync(
                db, repository, roleId, tenant, CancellationToken.None);
            (await db.PermissionGrants.CountAsync(grant =>
                grant.ProviderType == PermissionGrantProviderType.Role && grant.TenantId == tenantId))
                .Should().Be(HelpdeskPermissions.AdministratorPermissions.Count);

            var revoked = await db.PermissionGrants.SingleAsync(grant =>
                grant.PermissionName == HelpdeskPermissions.Tickets.Search && grant.TenantId == tenantId);
            db.PermissionGrants.Remove(revoked);
            await db.SaveChangesAsync();

            await HelpdeskPermissionDefaults.ReconcileAdministratorGrantsAsync(
                db, repository, roleId, tenant, CancellationToken.None);
            (await db.PermissionGrants.AnyAsync(grant =>
                grant.PermissionName == HelpdeskPermissions.Tickets.Search && grant.TenantId == tenantId))
                .Should().BeFalse();
        }
        finally
        {
            await DropSchemaAsync(connection, schema);
        }
    }

    [Fact]
    public async Task Administrator_legacy_upgrade_treats_a_missing_default_as_operator_removed()
    {
        var (connection, schema) = await CreateSchemaAsync();
        try
        {
            var tenantId = Guid.NewGuid().ToString();
            var tenant = new TenantId(tenantId);
            var roleId = new RoleId(Guid.NewGuid());
            await using var db = new HelpdeskDbContext(OptionsFor(connection));
            await db.Database.GetService<IRelationalDatabaseCreator>().CreateTablesAsync();
            var repository = CreateRepository(db);
            db.PermissionGrants.Add(new PermissionGrant(
                Guid.NewGuid(), new PermissionName(HelpdeskPermissions.Categories.Search),
                SubjectRef.ForRole(roleId), PermissionGrantScope.Tenant, tenant));
            await db.SaveChangesAsync();

            await HelpdeskPermissionDefaults.ReconcileAdministratorGrantsAsync(
                db, repository, roleId, tenant, CancellationToken.None);

            (await db.PermissionGrants.AnyAsync(grant =>
                grant.PermissionName == HelpdeskPermissions.Tickets.Search && grant.TenantId == tenantId))
                .Should().BeFalse();
            var provenanceName = HelpdeskPermissionDefaults.BuildGrantProvenanceName(
                SubjectRef.ForRole(roleId), PermissionGrantScope.Tenant,
                tenant, new PermissionName(HelpdeskPermissions.Tickets.Search));
            (await db.SettingValues.SingleAsync(setting => setting.Name == provenanceName)).Value
                .Should().Be(HelpdeskPermissionDefaults.OperatorRemovedProvenanceValue);
            (await db.PermissionGrants.CountAsync(grant =>
                grant.ProviderType == PermissionGrantProviderType.Role && grant.TenantId == tenantId))
                .Should().Be(1);
        }
        finally
        {
            await DropSchemaAsync(connection, schema);
        }
    }

    private static async Task<List<PermissionGrant>> PortalGrantsAsync(HelpdeskDbContext db, Guid tenantId)
        => await db.PermissionGrants.AsNoTracking().Where(grant =>
            grant.ProviderType == PermissionGrantProviderType.AuthenticationProviderRole &&
            grant.ProviderKey == HelpdeskPermissions.CustomerPortal.ApiKeyGrantRoleName &&
            grant.Scope == PermissionGrantScope.Tenant &&
            grant.TenantId == tenantId.ToString()).ToListAsync();

    private static async Task<string?> ProvenanceValueAsync(HelpdeskDbContext db, Guid tenantId, string permissionName)
    {
        var provenanceName = HelpdeskPermissionDefaults.BuildGrantProvenanceName(
            SubjectRef.ForProviderRole(
                ProviderRoleKey.Parse(HelpdeskPermissions.CustomerPortal.ApiKeyGrantRoleName)),
            PermissionGrantScope.Tenant, new TenantId(tenantId.ToString()), new PermissionName(permissionName));
        return (await db.SettingValues.AsNoTracking()
            .SingleOrDefaultAsync(setting => setting.Name == provenanceName))?.Value;
    }

    private static IPermissionGrantRepository CreateRepository(HelpdeskDbContext db)
        => new PermissionGrantRepository(
            new EfCoreDbContextAdapter(db),
            new Mock<ICurrentTenant>().Object,
            new DataFilterState());

    private static async Task RemoveStateKeyAsync(HelpdeskDbContext db, Guid tenantId)
    {
        var stateKey = HelpdeskPermissionDefaults.BuildPortalStateKey(tenantId);
        db.SettingValues.RemoveRange(db.SettingValues.Where(setting =>
            setting.Name == stateKey && setting.Scope == SettingScope.Global));
        await db.SaveChangesAsync();
    }

    private async Task<(string Connection, string Schema)> CreateSchemaAsync()
    {
        var schema = "seedprov_" + Guid.NewGuid().ToString("N")[..10];
        await using var connection = new NpgsqlConnection(_serverConnection);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"""CREATE SCHEMA IF NOT EXISTS "{schema}";""";
        await command.ExecuteNonQueryAsync();
        return (_serverConnection + ";Search Path=" + schema, schema);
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
}