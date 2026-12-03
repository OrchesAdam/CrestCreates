using System.Net.Http.Headers;
using CrestCreates.Application.Contracts.Permissions;
using CrestCreates.Application.Permissions;
using CrestCreates.Application.Settings;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.Core.Abstractions.Identity;
using CrestCreates.Domain.Permission;
using CrestCreates.Domain.Shared;
using CrestCreates.Domain.Shared.Permissions;
using CrestCreates.Domain.Shared.Settings;
using CrestCreates.Security.Abstractions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using CrestCreates.TestServices;
using CrestCreates.MultiTenancy.Abstract;
using Npgsql;
using SaaSHelpdesk.Domain.Entities;
using SaaSHelpdesk.Domain.Shared.Enums;
using SaaSHelpdesk.Domain.Shared.Permissions;
using SaaSHelpdesk.EntityFrameworkCore;
using SaaSHelpdesk.EntityFrameworkCore.TenantSchema;
using SaaSHelpdesk.Web;

namespace SaaSHelpdesk.Tests;

/// <summary>
/// Issue #129 S3-R1-HTTP129-01: the real Program pipeline (routing, tenant resolution, authentication,
/// capability projection, AppService and the unique unit of work) against two schemas of one
/// PostgreSQL database. Unlike the shared-connection fixture this host keeps the production
/// AddDbContext options contributor, so the tenant connection is selected from the resolved tenant.
/// </summary>
public sealed class DualTenantHttpAcceptanceTests : IAsyncLifetime
{
    private const string TenantName = "tenant-b";
    private const string TenantPassword = "Tenant123!";
    private const string TenantUserName = "tenant-admin";

    private readonly string _serverConnection =
        ExternalTestServices.RequiredConnectionString("CREST_HELPDESK_TEST_PG_CONNECTION", "PostgreSQL 16");

    private WebApplicationFactory<global::Program> _factory = null!;
    private string _baseConnection = null!;
    private string _hostSchema = null!;
    private string _tenantSchema = null!;
    private string _hostConnection = null!;
    private string _tenantConnection = null!;
    private Guid _tenantId;
    private Guid _tenantCustomerId;
    private readonly List<string> _extraSchemas = [];

    public async Task InitializeAsync()
    {
        var baseConnection = _serverConnection;
        _baseConnection = baseConnection;
        var hostSchema = "http_host_" + Guid.NewGuid().ToString("N")[..10];
        var tenantSchema = "http_tenant_" + Guid.NewGuid().ToString("N")[..10];
        _hostSchema = hostSchema;
        _tenantSchema = tenantSchema;
        CreateSchema(baseConnection, hostSchema);
        CreateSchema(baseConnection, tenantSchema);
        _hostConnection = baseConnection + ";Search Path=" + hostSchema;
        _tenantConnection = baseConnection + ";Search Path=" + tenantSchema;

        _factory = new WebApplicationFactory<global::Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");
                builder.ConfigureAppConfiguration((_, configuration) =>
                    configuration.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["ConnectionStrings:Default"] = _hostConnection,
                        ["CrestLogging:EnableFile"] = "false",
                        ["AuditLogging:IsEnabledForGetRequests"] = "false",
                        ["SeedIdentity:TenantId"] = "host",
                        ["SeedIdentity:RoleName"] = "Administrators",
                        ["SeedIdentity:UserName"] = "admin",
                        ["SeedIdentity:Email"] = "admin@helpdesk.local",
                        ["SeedIdentity:Password"] = "Admin123!",
                        ["OpenIddict:EnableDevelopmentEphemeralKeys"] = "true",
                        ["OpenIddict:Issuer"] = "https://localhost",
                    }));
            });

        // Starts the real host (module initialization, migrations, host seeding) against the host schema.
        using (var warmup = _factory.CreateClient())
        {
            var health = await warmup.GetAsync("/health");
            health.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        await WaitForHostSeedAsync();
        _tenantId = Guid.NewGuid();
        _tenantCustomerId = await ProvisionTenantAsync(
            _tenantId, TenantName, _tenantSchema, TenantUserName, TenantPassword, createCustomer: true);
    }

    public async Task DisposeAsync()
    {
        if (_factory is not null)
        {
            await _factory.DisposeAsync();
        }

        await using var connection = new NpgsqlConnection(_baseConnection);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        var extraDrops = string.Concat(_extraSchemas.Select(schema => $"""

            DROP SCHEMA IF EXISTS "{schema}" CASCADE;
            """));
        command.CommandText = $"""
            DROP SCHEMA IF EXISTS "{_hostSchema}" CASCADE;
            DROP SCHEMA IF EXISTS "{_tenantSchema}" CASCADE;
            """ + extraDrops;
        await command.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task H04_http_requests_select_the_resolved_tenant_and_isolate_reads_and_writes()
    {
        var tenantClient = await SignInTenantAdminAsync();
        var payload = $$"""
            {"title":"tenant b http ticket","description":"tenant b http ticket description",
             "priority":2,"type":2,"customerId":"{{_tenantCustomerId}}"}
            """;
        var created = await tenantClient.PostAsync("/api/ticket", new StringContent(
            payload, Encoding.UTF8, "application/json"));
        var createdBody = await created.Content.ReadAsStringAsync();
        created.StatusCode.Should().Be(HttpStatusCode.OK, createdBody);
        var ticketId = Guid.Parse(JsonDocument.Parse(createdBody)
            .RootElement.GetProperty("data").GetProperty("id").GetString()!);

        (await CountByTitleAsync(_tenantConnection, "tenant b http ticket")).Should().Be(1);
        (await CountByTitleAsync(_hostConnection, "tenant b http ticket")).Should().Be(0,
            "a tenant B write must never land in the host schema");

        var tenantList = await tenantClient.GetAsync("/api/ticket/all");
        tenantList.StatusCode.Should().Be(HttpStatusCode.OK);
        (await tenantList.Content.ReadAsStringAsync()).Should().Contain("tenant b http ticket");

        var hostClient = await SignInHostAdminAsync();
        var hostList = await hostClient.GetAsync("/api/ticket/all");
        hostList.StatusCode.Should().Be(HttpStatusCode.OK);
        (await hostList.Content.ReadAsStringAsync()).Should().NotContain("tenant b http ticket",
            "the host schema must not observe tenant B rows");

        // Missing precondition and stale stamp are rejected without touching the tenant row.
        var missingStamp = await tenantClient.DeleteAsync($"/api/ticket/{ticketId}");
        missingStamp.StatusCode.Should().Be((HttpStatusCode)428);
        var persisted = await ReadStampAsync(_tenantConnection, ticketId);
        persisted.Exists.Should().BeTrue();
        var stale = await tenantClient.PutAsync($"/api/ticket/{ticketId}", new StringContent(
            $$"""
              {"title":"stale tenant update","description":"stale tenant update description",
               "priority":2,"type":2,"categoryId":null,"concurrencyStamp":"00000000-0000-0000-0000-000000000000"}
              """,
            Encoding.UTF8,
            "application/json"));
        stale.StatusCode.Should().Be(HttpStatusCode.Conflict);
        persisted = await ReadStampAsync(_tenantConnection, ticketId);
        persisted.Title.Should().Be("tenant b http ticket");
        persisted.Exists.Should().BeTrue();

        // A provider-level failure after the in-memory write rolls the tenant transaction back.
        var stampBeforeFailure = persisted.Stamp;
        var invalidCategory = await tenantClient.PutAsync($"/api/ticket/{ticketId}", new StringContent(
            $$"""
              {"title":"failed tenant update","description":"failed tenant update description",
               "priority":2,"type":2,"categoryId":"{{Guid.NewGuid()}}","concurrencyStamp":"{{stampBeforeFailure}}"}
              """,
            Encoding.UTF8,
            "application/json"));
        invalidCategory.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        persisted = await ReadStampAsync(_tenantConnection, ticketId);
        persisted.Title.Should().Be("tenant b http ticket");
        persisted.Stamp.Should().Be(stampBeforeFailure,
            "the failed commit must roll back the tenant transaction and leave the stored stamp untouched");
    }

    [Fact]
    public async Task Agent_creation_from_tenant_uses_the_host_tenant_directory()
    {
        var tenantClient = await SignInTenantAdminAsync();
        var userName = "tenant-agent-" + Guid.NewGuid().ToString("N")[..10];
        var response = await tenantClient.PostAsync("/api/agent", new StringContent(
            $$"""
            {"userName":"{{userName}}","email":"{{userName}}@helpdesk.test","password":"{{TenantPassword}}","role":null}
            """,
            Encoding.UTF8, "application/json"));
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        await using var hostDatabase = new HelpdeskDbContext(OptionsFor(_hostConnection));
        (await hostDatabase.Users.AsNoTracking().AnyAsync(user => user.UserName == userName)).Should().BeTrue(
            "tenant user creation writes to the host identity directory");
        (await TenantSchemaTableExistsAsync("Users")).Should().BeFalse(
            "the tenant schema must not carry identity tables");
    }

    [Fact]
    public async Task Permission_backfill_provisions_an_already_initialized_tenant_directory()
    {
        var portalSubject = SubjectRef.ForProviderRole(
            ProviderRoleKey.Parse(HelpdeskPermissions.CustomerPortal.ApiKeyGrantRoleName));
        var portalTenant = new TenantId(_tenantId.ToString());
        var provenanceNames = new[]
        {
            HelpdeskPermissionDefaults.BuildGrantProvenanceName(portalSubject, PermissionGrantScope.Tenant,
                portalTenant, new PermissionName(HelpdeskPermissions.CustomerPortal.Create)),
            HelpdeskPermissionDefaults.BuildGrantProvenanceName(portalSubject, PermissionGrantScope.Tenant,
                portalTenant, new PermissionName(HelpdeskPermissions.CustomerPortal.Search)),
        };
        await using (var hostDb = new HelpdeskDbContext(OptionsFor(_hostConnection)))
        {
            hostDb.PermissionGrants.RemoveRange(hostDb.PermissionGrants.Where(grant =>
                grant.ProviderType == PermissionGrantProviderType.AuthenticationProviderRole &&
                grant.Scope == PermissionGrantScope.Tenant &&
                grant.TenantId == _tenantId.ToString()));
            hostDb.SettingValues.RemoveRange(hostDb.SettingValues.Where(value =>
                value.Name == HelpdeskPermissionDefaults.BuildPortalStateKey(_tenantId) ||
                provenanceNames.Contains(value.Name)));
            await hostDb.SaveChangesAsync();
        }

        using (var scope = _factory.Services.CreateScope())
        {
            var backfill = scope.ServiceProvider.GetRequiredService<HelpdeskDirectoryPermissionBackfill>();
            var first = await backfill.BackfillAsync();
            first.UpdatedTenantCount.Should().Be(1);
            first.Failures.Should().BeEmpty();
            var second = await backfill.BackfillAsync();
            second.UpdatedTenantCount.Should().Be(0);
            second.Failures.Should().BeEmpty();
        }

        await using (var hostDb = new HelpdeskDbContext(OptionsFor(_hostConnection)))
        {
            var grantNames = await hostDb.PermissionGrants
                .Where(grant => grant.ProviderType == PermissionGrantProviderType.AuthenticationProviderRole &&
                                grant.Scope == PermissionGrantScope.Tenant &&
                                grant.TenantId == _tenantId.ToString())
                .Select(grant => grant.PermissionName)
                .ToListAsync();
            grantNames.Should().BeEquivalentTo(new[]
            {
                HelpdeskPermissions.CustomerPortal.Create,
                HelpdeskPermissions.CustomerPortal.Search,
            });
        }

        (await TenantSchemaTableExistsAsync("PermissionGrants")).Should().BeFalse(
            "tenant databases hold no authorization schema");
    }

    [Fact]
    public async Task Directory_backfill_does_not_restore_a_revoked_portal_grant()
    {
        var portalSubject = SubjectRef.ForProviderRole(
            ProviderRoleKey.Parse(HelpdeskPermissions.CustomerPortal.ApiKeyGrantRoleName));
        await using (var hostDb = new HelpdeskDbContext(OptionsFor(_hostConnection)))
        {
            var revoked = await hostDb.PermissionGrants.SingleAsync(grant =>
                grant.ProviderType == PermissionGrantProviderType.AuthenticationProviderRole &&
                grant.Scope == PermissionGrantScope.Tenant &&
                grant.TenantId == _tenantId.ToString() &&
                grant.PermissionName == HelpdeskPermissions.CustomerPortal.Search);
            hostDb.PermissionGrants.Remove(revoked);
            hostDb.SettingValues.RemoveRange(hostDb.SettingValues.Where(value =>
                value.Name == HelpdeskPermissionDefaults.BuildPortalStateKey(_tenantId)));
            await hostDb.SaveChangesAsync();
        }

        using (var scope = _factory.Services.CreateScope())
        {
            var backfill = scope.ServiceProvider.GetRequiredService<HelpdeskDirectoryPermissionBackfill>();
            var result = await backfill.BackfillAsync();
            result.Failures.Should().BeEmpty();
        }

        await using (var hostDb = new HelpdeskDbContext(OptionsFor(_hostConnection)))
        {
            var names = await hostDb.PermissionGrants
                .Where(grant => grant.ProviderType == PermissionGrantProviderType.AuthenticationProviderRole &&
                                grant.Scope == PermissionGrantScope.Tenant &&
                                grant.TenantId == _tenantId.ToString())
                .Select(grant => grant.PermissionName)
                .ToListAsync();
            names.Should().NotContain(HelpdeskPermissions.CustomerPortal.Search);
            names.Should().Contain(HelpdeskPermissions.CustomerPortal.Create);
        }

        await using (var restore = new HelpdeskDbContext(OptionsFor(_hostConnection)))
        {
            restore.PermissionGrants.Add(new PermissionGrant(
                Guid.NewGuid(), new PermissionName(HelpdeskPermissions.CustomerPortal.Search),
                portalSubject, PermissionGrantScope.Tenant, new TenantId(_tenantId.ToString())));
            await restore.SaveChangesAsync();
        }
    }

    [Fact]
    public async Task Customer_portal_permissions_are_provisioned_in_the_host_directory()
    {
        using (var scope = _factory.Services.CreateScope())
        {
            scope.ServiceProvider.GetServices<ITenantDataSeedContributor>()
                .Should().Contain(contributor => contributor is HelpdeskTenantPortalGrantContributor);
        }

        await using (var hostDb = new HelpdeskDbContext(OptionsFor(_hostConnection)))
        {
            var names = await hostDb.PermissionGrants
                .Where(grant => grant.ProviderType == PermissionGrantProviderType.AuthenticationProviderRole &&
                                grant.Scope == PermissionGrantScope.Tenant &&
                                grant.TenantId == _tenantId.ToString())
                .Select(grant => grant.PermissionName)
                .ToListAsync();
            names.Should().BeEquivalentTo(new[]
            {
                HelpdeskPermissions.CustomerPortal.Create,
                HelpdeskPermissions.CustomerPortal.Search,
            });
        }

        (await TenantSchemaTableExistsAsync("PermissionGrants")).Should().BeFalse(
            "tenant databases hold no authorization schema");

        var apiKey = await ReadCustomerApiKeyAsync(_tenantConnection, _tenantCustomerId);
        var client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
        });
        client.DefaultRequestHeaders.Add("X-Tenant-Id", TenantName);
        client.DefaultRequestHeaders.Add("X-Customer-Key", apiKey);

        var list = await client.GetAsync("/api/customer-portal/my-tickets");
        list.StatusCode.Should().Be(HttpStatusCode.OK, await list.Content.ReadAsStringAsync());

        var created = await client.PostAsync("/api/customer-portal/create-ticket", new StringContent(
            """{"title":"tenant portal ticket","description":"created in the tenant portal","priority":2,"type":2}""",
            Encoding.UTF8, "application/json"));
        var body = await created.Content.ReadAsStringAsync();
        created.StatusCode.Should().Be(HttpStatusCode.OK, body);
        JsonDocument.Parse(body).RootElement.GetProperty("data").GetProperty("customerId").GetGuid()
            .Should().Be(_tenantCustomerId);
    }

    [Fact]
    public async Task Tenant_admin_can_revoke_the_provisioned_portal_grant_in_the_host_directory()
    {
        var apiKey = await ReadCustomerApiKeyAsync(_tenantConnection, _tenantCustomerId);
        var portalClient = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
        });
        portalClient.DefaultRequestHeaders.Add("X-Tenant-Id", TenantName);
        portalClient.DefaultRequestHeaders.Add("X-Customer-Key", apiKey);
        (await portalClient.GetAsync("/api/customer-portal/my-tickets")).StatusCode.Should().Be(HttpStatusCode.OK);

        var tenantClient = await SignInTenantAdminAsync();
        var path = $"/api/permission-grants/authentication-provider-role/{Uri.EscapeDataString(HelpdeskPermissions.CustomerPortal.ApiKeyGrantRoleName)}";
        var payload = new
        {
            PermissionName = HelpdeskPermissions.CustomerPortal.Search,
            Scope = PermissionGrantScope.Tenant,
            TenantId = _tenantId.ToString(),
        };
        using (var revoke = new HttpRequestMessage(HttpMethod.Delete, path)
        {
            Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json"),
        })
        {
            var revoked = await tenantClient.SendAsync(revoke);
            var revokedBody = await revoked.Content.ReadAsStringAsync();
            revoked.StatusCode.Should().Be(HttpStatusCode.OK, revokedBody);
        }

        try
        {
            var forbidden = await portalClient.GetAsync("/api/customer-portal/my-tickets");
            forbidden.StatusCode.Should().Be(HttpStatusCode.Forbidden, await forbidden.Content.ReadAsStringAsync());
        }
        finally
        {
            using (var grant = new HttpRequestMessage(HttpMethod.Post, path)
            {
                Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json"),
            })
            {
                var restored = await tenantClient.SendAsync(grant);
                var restoredBody = await restored.Content.ReadAsStringAsync();
                restored.StatusCode.Should().Be(HttpStatusCode.OK, restoredBody);
            }
            (await portalClient.GetAsync("/api/customer-portal/my-tickets")).StatusCode.Should().Be(HttpStatusCode.OK);
        }
    }

    [Fact]
    public async Task Tenant_admin_cannot_reach_global_scope_grants()
    {
        var tenantClient = await SignInTenantAdminAsync();
        var path = $"/api/permission-grants/authentication-provider-role/{Uri.EscapeDataString(HelpdeskPermissions.CustomerPortal.ApiKeyGrantRoleName)}";
        var payload = new
        {
            PermissionName = HelpdeskPermissions.CustomerPortal.Create,
            Scope = PermissionGrantScope.Global,
            TenantId = (string?)null,
        };
        var denied = await tenantClient.PostAsync(path,
            new StringContent(System.Text.Json.JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json"));
        var deniedBody = await denied.Content.ReadAsStringAsync();
        denied.StatusCode.Should().Be(HttpStatusCode.BadRequest, deniedBody);

        using var scope = _factory.Services.CreateScope();
        var directory = scope.ServiceProvider.GetRequiredService<HelpdeskDbContext>();
        (await directory.PermissionGrants.AsNoTracking().AnyAsync(grant =>
                grant.ProviderType == PermissionGrantProviderType.AuthenticationProviderRole &&
                grant.Scope == PermissionGrantScope.Global))
            .Should().BeFalse("a tenant admin must never create Global authorization rows");
    }

    [Fact]
    public async Task Default_sla_setting_zero_disables_the_fallback_due_date()
    {
        const string settingName = "SaaSHelpdesk.DefaultSLAResponseHours";
        var client = await SignInTenantAdminAsync();
        var customer = await CreateTenantCustomerAsync("SLA Setting Customer");
        var agent = await CreateTenantUserAsync("sla-agent");
        var ticket = await CreateTenantTicketAsync(customer, "SLA setting ticket");

        var stored = await client.PutAsync($"/api/settings/current-tenant/{settingName}",
            new StringContent("""{"value":"0"}""", Encoding.UTF8, "application/json"));
        var storedBody = await stored.Content.ReadAsStringAsync();
        stored.StatusCode.Should().Be(HttpStatusCode.OK, storedBody);
        try
        {
            var response = await client.GetAsync($"/api/ticket/assign?id={ticket}&agentId={agent}");
            var body = await response.Content.ReadAsStringAsync();
            response.StatusCode.Should().Be(HttpStatusCode.OK, body);
            JsonDocument.Parse(body).RootElement.GetProperty("data").GetProperty("dueDate").ValueKind
                .Should().Be(JsonValueKind.Null, "a zero-value default SLA setting disables the fallback due date");
        }
        finally
        {
            await client.DeleteAsync($"/api/settings/current-tenant/{settingName}");
        }
    }

    [Fact]
    public async Task Role_membership_removal_takes_effect_with_the_same_access_token()
    {
        using var client = await SignInTenantAdminAsync();
        using var beforeRemoval = await client.GetAsync("/api/ticket/all");
        beforeRemoval.StatusCode.Should().Be(HttpStatusCode.OK);

        await using (var directory = new HelpdeskDbContext(OptionsFor(_hostConnection)))
        {
            var tenantKey = _tenantId.ToString();
            var userId = await directory.Users
                .Where(user => user.TenantId == tenantKey && user.UserName == TenantUserName)
                .Select(user => user.Id)
                .SingleAsync();
            var membership = await directory.UserRoles.SingleAsync(link => link.UserId == userId);
            directory.UserRoles.Remove(membership);
            await directory.SaveChangesAsync();
        }

        using var afterRemoval = await client.GetAsync("/api/ticket/all");
        afterRemoval.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task ResourceAcl_management_round_trip_persists_in_the_host_directory()
    {
        const string resourceType = "Ticket";
        var permission = HelpdeskPermissions.Tickets.Search;
        var resourceId = Guid.NewGuid().ToString();
        var subjectKey = Guid.NewGuid().ToString();
        var client = await SignInTenantAdminAsync();

        var upsert = await client.PostAsync("/api/resource-acls/entries",
            AclChangeBody(resourceType, resourceId, permission, "User", subjectKey));
        var upsertBody = await upsert.Content.ReadAsStringAsync();
        upsert.StatusCode.Should().Be(HttpStatusCode.OK, upsertBody);

        // ACL rows are tenant truth stored in the host directory, not in the tenant business schema.
        var rows = await ReadAclRowsAsync(_hostConnection, resourceType, resourceId);
        rows.Should().ContainSingle();
        rows[0].TenantId.Should().Be(_tenantId.ToString("D"));
        rows[0].SubjectKind.Should().Be((int)PermissionGrantProviderType.User);
        rows[0].SubjectKey.Should().Be(subjectKey);
        rows[0].Effect.Should().Be((int)ResourceAclEffect.Allow);

        var get = await client.GetAsync(
            $"/api/resource-acls/entries?resourceType={resourceType}&resourceId={resourceId}");
        var getBody = await get.Content.ReadAsStringAsync();
        get.StatusCode.Should().Be(HttpStatusCode.OK, getBody);
        var entries = JsonDocument.Parse(getBody).RootElement.GetProperty("data");
        entries.GetArrayLength().Should().Be(1);
        entries[0].GetProperty("resourceType").GetString().Should().Be(resourceType);
        entries[0].GetProperty("resourceId").GetString().Should().Be(resourceId);
        entries[0].GetProperty("permissionName").GetString().Should().Be(permission);
        entries[0].GetProperty("subjectKind").GetString().Should().Be("User");
        entries[0].GetProperty("subjectKey").GetString().Should().Be(subjectKey);
        entries[0].GetProperty("effect").GetString().Should().Be("Allow");

        // The same triple upserted again is an idempotent update, not a duplicate row.
        var deny = await SendJsonAsync(client, HttpMethod.Post, "/api/resource-acls/entries",
            AclChangeBody(resourceType, resourceId, permission, "User", subjectKey, "Deny"));
        var denyBody = await deny.Content.ReadAsStringAsync();
        deny.StatusCode.Should().Be(HttpStatusCode.OK, denyBody);
        rows = await ReadAclRowsAsync(_hostConnection, resourceType, resourceId);
        rows.Should().ContainSingle();
        rows[0].Effect.Should().Be((int)ResourceAclEffect.Deny);

        // Remove deletes the addressed row only.
        var remove = await SendJsonAsync(client, HttpMethod.Delete, "/api/resource-acls/entries",
            AclChangeBody(resourceType, resourceId, permission, "User", subjectKey, "Deny"));
        var removeBody = await remove.Content.ReadAsStringAsync();
        remove.StatusCode.Should().Be(HttpStatusCode.OK, removeBody);
        (await ReadAclRowsAsync(_hostConnection, resourceType, resourceId)).Should().BeEmpty();

        // By-resource cleanup removes every subject row of the resource in one call.
        foreach (var (kind, key) in new[]
                 {
                     ("User", Guid.NewGuid().ToString()),
                     ("Role", Guid.NewGuid().ToString()),
                 })
        {
            var seeded = await client.PostAsync("/api/resource-acls/entries",
                AclChangeBody(resourceType, resourceId, permission, kind, key));
            seeded.StatusCode.Should().Be(HttpStatusCode.OK, await seeded.Content.ReadAsStringAsync());
        }

        var cleared = await client.DeleteAsync(
            $"/api/resource-acls/by-resource?resourceType={resourceType}&resourceId={resourceId}");
        var clearedBody = await cleared.Content.ReadAsStringAsync();
        cleared.StatusCode.Should().Be(HttpStatusCode.OK, clearedBody);
        JsonDocument.Parse(clearedBody).RootElement.GetProperty("data")
            .GetProperty("deletedCount").GetInt32().Should().Be(2);
        (await ReadAclRowsAsync(_hostConnection, resourceType, resourceId)).Should().BeEmpty();
    }

    [Fact]
    public async Task ResourceAcl_rows_are_isolated_between_tenants()
    {
        const string resourceType = "Ticket";
        var permission = HelpdeskPermissions.Tickets.Search;
        var resourceId = Guid.NewGuid().ToString();
        var subjectB = Guid.NewGuid().ToString();
        var clientB = await SignInTenantAdminAsync();
        var seededB = await clientB.PostAsync("/api/resource-acls/entries",
            AclChangeBody(resourceType, resourceId, permission, "User", subjectB));
        seededB.StatusCode.Should().Be(HttpStatusCode.OK, await seededB.Content.ReadAsStringAsync());

        var schemaC = "http_tenant_c_" + Guid.NewGuid().ToString("N")[..10];
        _extraSchemas.Add(schemaC);
        CreateSchema(_baseConnection, schemaC);
        var tenantCId = Guid.NewGuid();
        await ProvisionTenantAsync(tenantCId, "tenant-c", schemaC, "tenant-c-admin", TenantPassword, createCustomer: false);
        var clientC = await SignInAsync("tenant-c-admin", TenantPassword, "tenant-c");

        // The second tenant cannot observe the first tenant's row for the same resource.
        var invisible = await clientC.GetAsync(
            $"/api/resource-acls/entries?resourceType={resourceType}&resourceId={resourceId}");
        var invisibleBody = await invisible.Content.ReadAsStringAsync();
        invisible.StatusCode.Should().Be(HttpStatusCode.OK, invisibleBody);
        JsonDocument.Parse(invisibleBody).RootElement.GetProperty("data").GetArrayLength().Should().Be(0);

        var subjectC = Guid.NewGuid().ToString();
        var seededC = await clientC.PostAsync("/api/resource-acls/entries",
            AclChangeBody(resourceType, resourceId, permission, "User", subjectC));
        seededC.StatusCode.Should().Be(HttpStatusCode.OK, await seededC.Content.ReadAsStringAsync());

        var visibleB = await clientB.GetAsync(
            $"/api/resource-acls/entries?resourceType={resourceType}&resourceId={resourceId}");
        var visibleBBody = await visibleB.Content.ReadAsStringAsync();
        var entriesB = JsonDocument.Parse(visibleBBody).RootElement.GetProperty("data");
        entriesB.GetArrayLength().Should().Be(1);
        entriesB[0].GetProperty("subjectKey").GetString().Should().Be(subjectB);

        var visibleC = await clientC.GetAsync(
            $"/api/resource-acls/entries?resourceType={resourceType}&resourceId={resourceId}");
        var visibleCBody = await visibleC.Content.ReadAsStringAsync();
        var entriesC = JsonDocument.Parse(visibleCBody).RootElement.GetProperty("data");
        entriesC.GetArrayLength().Should().Be(1);
        entriesC[0].GetProperty("subjectKey").GetString().Should().Be(subjectC);

        var rows = await ReadAclRowsAsync(_hostConnection, resourceType, resourceId);
        rows.Should().HaveCount(2);
        rows.Select(row => row.TenantId).Should().BeEquivalentTo(
            new[] { _tenantId.ToString("D"), tenantCId.ToString("D") });
    }

    [Fact]
    public async Task ResourceAcl_rejects_deny_for_non_user_subjects_and_undefined_permissions()
    {
        const string resourceType = "Ticket";
        var resourceId = Guid.NewGuid().ToString();
        var client = await SignInTenantAdminAsync();

        var denyRole = await client.PostAsync("/api/resource-acls/entries",
            AclChangeBody(resourceType, resourceId, HelpdeskPermissions.Tickets.Search,
                "Role", Guid.NewGuid().ToString(), "Deny"));
        var denyRoleBody = await denyRole.Content.ReadAsStringAsync();
        denyRole.StatusCode.Should().Be(HttpStatusCode.BadRequest, denyRoleBody);
        JsonDocument.Parse(denyRoleBody).RootElement.GetProperty("code").GetString()
            .Should().Be("Crest.Request.InvalidArgument",
                "a Deny targeting a role subject is rejected by the typed ACL record guard");

        var undefined = await client.PostAsync("/api/resource-acls/entries",
            AclChangeBody(resourceType, resourceId, "Tickets.NotDefined",
                "User", Guid.NewGuid().ToString()));
        var undefinedBody = await undefined.Content.ReadAsStringAsync();
        undefined.StatusCode.Should().Be(HttpStatusCode.BadRequest, undefinedBody);
        JsonDocument.Parse(undefinedBody).RootElement.GetProperty("code").GetString()
            .Should().Be("Crest.Operation.Invalid",
                "an ACL row may only reference a permission defined in the catalog");

        (await ReadAclRowsAsync(_hostConnection, resourceType, resourceId)).Should().BeEmpty(
            "rejected writes must leave no ACL side effect");
    }

    [Fact]
    public async Task ResourceAcl_requires_tenant_context_and_management_permission()
    {
        const string resourceType = "Ticket";
        var permission = HelpdeskPermissions.Tickets.Search;
        var resourceId = Guid.NewGuid().ToString();

        // Host admins are superadmins, but ACL management is tenant truth: without a resolved
        // tenant the capability context requirement (CAPABILITY_CONTEXT_REQUIRED) rejects the
        // request before the handler and surfaces on the wire as AUTH_FORBIDDEN.
        var hostClient = await SignInHostAdminAsync();
        hostClient.DefaultRequestHeaders.Remove("X-Tenant-Id");
        var hostUpsert = await hostClient.PostAsync("/api/resource-acls/entries",
            AclChangeBody(resourceType, resourceId, permission, "User", Guid.NewGuid().ToString()));
        var hostBody = await hostUpsert.Content.ReadAsStringAsync();
        hostUpsert.StatusCode.Should().Be(HttpStatusCode.Forbidden, hostBody);
        var hostError = JsonDocument.Parse(hostBody).RootElement;
        hostError.GetProperty("code").GetString().Should().Be("Crest.Auth.Forbidden");
        hostError.GetProperty("statusCode").GetInt32().Should().Be(403);

        // An authenticated tenant principal without PermissionManagement grants is denied by the
        // capability permission evaluation (a different failure kind than the context requirement).
        var userName = await CreateTenantUserWithoutGrantsAsync();
        var plainClient = await SignInAsync(userName, TenantPassword, TenantName);
        var plainGet = await plainClient.GetAsync(
            $"/api/resource-acls/entries?resourceType={resourceType}&resourceId={resourceId}");
        var plainGetBody = await plainGet.Content.ReadAsStringAsync();
        plainGet.StatusCode.Should().Be(HttpStatusCode.Forbidden, plainGetBody);
        JsonDocument.Parse(plainGetBody).RootElement.GetProperty("code").GetString()
            .Should().Be("Crest.Auth.Forbidden");

        var plainUpsert = await plainClient.PostAsync("/api/resource-acls/entries",
            AclChangeBody(resourceType, resourceId, permission, "User", Guid.NewGuid().ToString()));
        var plainUpsertBody = await plainUpsert.Content.ReadAsStringAsync();
        plainUpsert.StatusCode.Should().Be(HttpStatusCode.Forbidden, plainUpsertBody);

        (await ReadAclRowsAsync(_hostConnection, resourceType, resourceId)).Should().BeEmpty(
            "denied requests must leave no ACL side effect");
    }

    private async Task<HttpClient> SignInTenantAdminAsync()
        => await SignInAsync(TenantUserName, TenantPassword, TenantName);

    private async Task<HttpClient> SignInHostAdminAsync()
        => await SignInAsync("admin", "Admin123!", "host");

    private async Task<HttpClient> SignInAsync(string userName, string password, string tenant)
    {
        var client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
        });
        client.DefaultRequestHeaders.Add("X-Tenant-Id", tenant);
        var response = await client.PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "password",
            ["username"] = userName,
            ["password"] = password,
            ["client_id"] = "crestcreates-client",
            ["scope"] = "openid profile offline_access",
        }));
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", JsonDocument.Parse(body).RootElement.GetProperty("access_token").GetString());
        return client;
    }

    private async Task WaitForHostSeedAsync()
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < deadline)
        {
            await using var connection = new NpgsqlConnection(_hostConnection);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT to_regclass('\"Users\"') IS NOT NULL;";
            if ((await command.ExecuteScalarAsync()) is true)
            {
                command.CommandText = "SELECT EXISTS (SELECT 1 FROM \"Users\" WHERE \"UserName\" = 'admin');";
                if (await command.ExecuteScalarAsync() is true)
                {
                    command.CommandText = "SELECT EXISTS (SELECT 1 FROM \"SettingValues\" WHERE \"Name\" = 'Helpdesk.PermissionDefaults.Host.V2');";
                    if (await command.ExecuteScalarAsync() is true)
                    {
                        return;
                    }
                }
            }

            await Task.Delay(100);
        }

        throw new TimeoutException("The host did not finish migrations and seed identity within 30 seconds.");
    }

    private async Task<Guid> ProvisionTenantAsync(
        Guid tenantId, string tenantName, string schema, string userName, string password, bool createCustomer)
    {
        var tenantConnection = _baseConnection + ";Search Path=" + schema;
        await using (var tenantDb = new HelpdeskTenantDbContext(TenantOptionsFor(tenantConnection)))
        {
            await tenantDb.Database.MigrateAsync();
        }

        using var scope = _factory.Services.CreateScope();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
        var tenantKey = tenantId.ToString();
        var role = new Role(Guid.NewGuid(), "Administrators", tenantKey)
        {
            DisplayName = "Administrators",
            IsActive = true,
            CreationTime = DateTime.UtcNow,
        };
        var user = new User(Guid.NewGuid(), userName, userName + "@helpdesk.test", tenantKey)
        {
            PasswordHash = hasher.HashPassword(password),
            IsActive = true,
            CreationTime = DateTime.UtcNow,
            LastPasswordChangeTime = DateTime.UtcNow,
        };
        // Identity lives in the host directory; the tenant schema carries business tables only.
        await using (var directory = new HelpdeskDbContext(OptionsFor(_hostConnection)))
        {
            directory.Roles.Add(role);
            directory.Users.Add(user);
            directory.UserRoles.Add(new UserRole(Guid.NewGuid(), user.Id, role.Id, tenantKey));
            await directory.SaveChangesAsync();
        }

        var customerId = Guid.Empty;
        if (createCustomer)
        {
            customerId = Guid.NewGuid();
            await using var tenantDb = new HelpdeskTenantDbContext(TenantOptionsFor(tenantConnection));
            tenantDb.Customers.Add(new Customer(customerId, "Tenant HTTP Customer", "tenant-http@test.local", tenantId));
            await tenantDb.SaveChangesAsync();
        }

        await using (var hostDb = new HelpdeskDbContext(OptionsFor(_hostConnection)))
        {
            hostDb.Tenants.Add(new Tenant(tenantId, tenantName)
            {
                DisplayName = tenantName,
                IsActive = true,
                LifecycleState = TenantLifecycleState.Active,
                CreationTime = DateTime.UtcNow,
            });
            hostDb.TenantConnectionStrings.Add(new TenantConnectionString(
                Guid.NewGuid(), tenantId, TenantConnectionString.DefaultName, tenantConnection));
            await hostDb.SaveChangesAsync();
        }

        await scope.ServiceProvider.GetRequiredService<ITenantDatabaseStore>()
            .ReserveAsync(tenantId, tenantConnection);

        // The tenant admin is a plain subject: business reach comes from explicit, catalog-validated
        // directory grants on the tenant's Administrators role, never from a superadmin fact.
        var grantManager = scope.ServiceProvider.GetRequiredService<IPermissionGrantManager>();
        var subject = SubjectRef.ForRole(new RoleId(role.Id));
        var tenantIdValue = new TenantId(tenantKey);
        var tenantAdminPermissions = HelpdeskPermissions.AdministratorPermissions
            .Concat(new[]
            {
                PermissionManagementPermissions.Read,
                PermissionManagementPermissions.Manage,
                SettingManagementPermissions.Read,
                SettingManagementPermissions.Manage,
                PlatformHttpPermissions.Users.Manage,
            });
        foreach (var permissionName in tenantAdminPermissions)
        {
            await grantManager.GrantAsync(new PermissionGrantInfo
            {
                PermissionName = new PermissionName(permissionName),
                Subject = subject,
                Scope = PermissionGrantScope.Tenant,
                TenantId = tenantIdValue,
            });
        }

        var orchestrator = scope.ServiceProvider.GetRequiredService<CrestCreates.MultiTenancy.TenantInitializationOrchestrator>();
        var result = await orchestrator.InitializeAsync(new TenantInitializationContext
        {
            TenantId = tenantId,
            TenantName = tenantName,
            ConnectionString = tenantConnection,
            CorrelationId = Guid.NewGuid().ToString(),
        });
        result.Success.Should().BeTrue(string.Join("; ", result.Steps.Select(step => $"{step.Name}:{step.Status}:{step.Error}")));
        return customerId;
    }

    private static async Task<string> ReadCustomerApiKeyAsync(string connectionString, Guid customerId)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """SELECT "ApiKey" FROM "Customers" WHERE "Id" = @id;""";
        command.Parameters.AddWithValue("id", customerId);
        return (string)(await command.ExecuteScalarAsync())!;
    }

    private static async Task<int> CountByTitleAsync(string connectionString, string title)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """SELECT COUNT(*) FROM "Tickets" WHERE "Title" = @title;""";
        command.Parameters.AddWithValue("title", title);
        return Convert.ToInt32(await command.ExecuteScalarAsync());
    }

    private static async Task<(bool Exists, string Title, string Stamp)> ReadStampAsync(
        string connectionString,
        Guid ticketId)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """SELECT "Title", "ConcurrencyStamp" FROM "Tickets" WHERE "Id" = @id;""";
        command.Parameters.AddWithValue("id", ticketId);
        await using var reader = await command.ExecuteReaderAsync();
        return await reader.ReadAsync()
            ? (true, reader.GetString(0), reader.IsDBNull(1) ? string.Empty : reader.GetString(1))
            : (false, string.Empty, string.Empty);
    }

    private static StringContent AclChangeBody(
        string resourceType,
        string resourceId,
        string permissionName,
        string subjectKind,
        string subjectKey,
        string effect = "Allow")
        => new(
            JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["resourceType"] = resourceType,
                ["resourceId"] = resourceId,
                ["permissionName"] = permissionName,
                ["subjectKind"] = subjectKind,
                ["subjectKey"] = subjectKey,
                ["effect"] = effect,
            }),
            Encoding.UTF8,
            "application/json");

    private static Task<HttpResponseMessage> SendJsonAsync(
        HttpClient client, HttpMethod method, string path, HttpContent content)
        => client.SendAsync(new HttpRequestMessage(method, path) { Content = content });

    private sealed record AclRow(string TenantId, int SubjectKind, string SubjectKey, int Effect);

    private static async Task<List<AclRow>> ReadAclRowsAsync(
        string connectionString, string resourceType, string resourceId)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT "TenantId", "SubjectKind", "SubjectKey", "Effect"
            FROM "ResourceAclEntries"
            WHERE "ResourceType" = @resourceType AND "ResourceId" = @resourceId
            ORDER BY "SubjectKey";
            """;
        command.Parameters.AddWithValue("resourceType", resourceType);
        command.Parameters.AddWithValue("resourceId", resourceId);
        var rows = new List<AclRow>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add(new AclRow(reader.GetString(0), reader.GetInt32(1), reader.GetString(2), reader.GetInt32(3)));
        }

        return rows;
    }

    private async Task<string> CreateTenantUserWithoutGrantsAsync()
    {
        var userName = "acl-plain-" + Guid.NewGuid().ToString("N")[..10];
        using var scope = _factory.Services.CreateScope();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
        await using var directory = new HelpdeskDbContext(OptionsFor(_hostConnection));
        directory.Users.Add(new User(Guid.NewGuid(), userName, userName + "@helpdesk.test", _tenantId.ToString())
        {
            PasswordHash = hasher.HashPassword(TenantPassword),
            IsActive = true,
            CreationTime = DateTime.UtcNow,
            LastPasswordChangeTime = DateTime.UtcNow,
        });
        await directory.SaveChangesAsync();
        return userName;
    }

    private static void CreateSchema(string connectionString, string schema)
    {
        using var connection = new NpgsqlConnection(connectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"""CREATE SCHEMA IF NOT EXISTS "{schema}";""";
        command.ExecuteNonQuery();
    }

    private async Task<Guid> CreateTenantCustomerAsync(string name)
    {
        var customerId = Guid.NewGuid();
        using (var scope = _factory.Services.CreateScope())
        {
            var tenant = await scope.ServiceProvider.GetRequiredService<HelpdeskDbContext>()
                .Tenants.IgnoreQueryFilters().SingleAsync(item => item.Id == _tenantId);
            await using var tenantDb = new HelpdeskTenantDbContext(TenantOptionsFor(_tenantConnection));
            tenantDb.Customers.Add(new Customer(customerId, name, $"sla-setting_{Guid.NewGuid():N}@test.local", tenant.Id));
            await tenantDb.SaveChangesAsync();
        }

        return customerId;
    }

    private async Task<Guid> CreateTenantUserAsync(string prefix)
    {
        var userId = Guid.NewGuid();
        using var scope = _factory.Services.CreateScope();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
        await using var directory = new HelpdeskDbContext(OptionsFor(_hostConnection));
        directory.Users.Add(new User(userId, prefix + "_" + Guid.NewGuid().ToString("N")[..8],
            prefix + "_" + Guid.NewGuid().ToString("N") + "@helpdesk.test", _tenantId.ToString())
        {
            PasswordHash = hasher.HashPassword(TenantPassword),
            IsActive = true,
            CreationTime = DateTime.UtcNow,
        });
        await directory.SaveChangesAsync();
        return userId;
    }

    private async Task<Guid> CreateTenantTicketAsync(Guid customerId, string title)
    {
        var ticketId = Guid.NewGuid();
        await using var tenantDb = new HelpdeskTenantDbContext(TenantOptionsFor(_tenantConnection));
        tenantDb.Tickets.Add(new Ticket(ticketId, title, "SLA setting ticket body",
            TicketPriority.Medium, TicketType.Incident, customerId));
        await tenantDb.SaveChangesAsync();
        return ticketId;
    }

    private async Task<bool> TenantSchemaTableExistsAsync(string table)
    {
        await using var connection = new NpgsqlConnection(_tenantConnection);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT to_regclass(@name) IS NOT NULL;";
        command.Parameters.AddWithValue("name", $"\"{table}\"");
        return (bool)(await command.ExecuteScalarAsync())!;
    }

    private static DbContextOptions<HelpdeskDbContext> OptionsFor(string connectionString)
        => new DbContextOptionsBuilder<HelpdeskDbContext>()
            .UseNpgsql(connectionString)
            .Options;

    private static DbContextOptions<HelpdeskTenantDbContext> TenantOptionsFor(string connectionString)
        => new DbContextOptionsBuilder<HelpdeskTenantDbContext>()
            .UseNpgsql(connectionString)
            .Options;
}
