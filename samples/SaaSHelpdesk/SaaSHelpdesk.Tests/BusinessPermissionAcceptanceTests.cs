using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Application.Identity;
using CrestCreates.Application.Contracts.Permissions;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.Core.Abstractions.Identity;
using CrestCreates.Domain.Permission;
using CrestCreates.Domain.Repositories.Permission;
using CrestCreates.Domain.Settings;
using CrestCreates.Domain.Shared.Permissions;
using CrestCreates.Domain.Shared.Settings;
using CrestCreates.MultiTenancy.Abstract;
using CrestCreates.Security.Abstractions;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using SaaSHelpdesk.Domain.Entities;
using SaaSHelpdesk.Domain.Shared.Enums;
using SaaSHelpdesk.Domain.Shared.Permissions;
using SaaSHelpdesk.EntityFrameworkCore;
using Xunit;

namespace SaaSHelpdesk.Tests;

public class BusinessPermissionAcceptanceTests : BaseTest
{
    private const string PlainPassword = "Agent123!";

    public BusinessPermissionAcceptanceTests(Fixtures.HelpdeskWebApplicationFactory factory)
        : base(factory)
    {
    }

    [Fact]
    public async Task Anonymous_requests_are_rejected_for_every_business_area()
    {
        var adminId = await HostUserIdAsync();
        var client = CreateTenantClient(HostTenantId);
        var paths = new[]
        {
            "/api/ticket/all",
            "/api/customer/all",
            "/api/category/tree",
            "/api/knowledge-base/popular",
            "/api/s-l-a-policy/all",
            "/api/dashboard/summary",
            $"/api/agent/{adminId}",
            "/api/customer-portal/my-tickets",
        };

        foreach (var path in paths)
        {
            var response = await client.GetAsync(path);
            response.StatusCode.Should().Be(HttpStatusCode.Unauthorized, $"{path} must require authentication");
        }
    }

    [Theory]
    [InlineData("/api/ticket/all", HelpdeskPermissions.Tickets.Search)]
    [InlineData("/api/customer/all", HelpdeskPermissions.Customers.Search)]
    [InlineData("/api/category/tree", HelpdeskPermissions.Categories.Search)]
    [InlineData("/api/knowledge-base/popular", HelpdeskPermissions.KnowledgeBase.Search)]
    [InlineData("/api/s-l-a-policy/all", HelpdeskPermissions.SLAPolicies.Search)]
    [InlineData("/api/dashboard/summary", HelpdeskPermissions.Dashboard.Search)]
    public async Task Grant_and_revocation_are_enforced_on_the_next_http_request(string path, string permission)
    {
        var userId = await CreateUserAsync(HostTenantId, roleName: null);
        var (client, _) = await CreateAuthenticatedClientAsync(UserName(userId), PlainPassword, HostTenantId);

        await AssertForbiddenAsync(await client.GetAsync(path), permission);
        await ChangeUserGrantAsync(userId, permission, grant: true);
        (await client.GetAsync(path)).StatusCode.Should().Be(HttpStatusCode.OK);
        await ChangeUserGrantAsync(userId, permission, grant: false);
        await AssertForbiddenAsync(await client.GetAsync(path), permission);
    }

    [Fact]
    public async Task Authenticated_super_admin_needs_a_resolved_tenant_for_ticket_http()
    {
        var (client, _) = await CreateAuthenticatedAdminClientAsync();
        using (client)
        {
            using var admitted = await client.GetAsync("/api/ticket/all");
            admitted.StatusCode.Should().Be(HttpStatusCode.OK);

            client.DefaultRequestHeaders.Remove("X-Tenant-Id");
            using var denied = await client.GetAsync("/api/ticket/all");
            denied.StatusCode.Should().Be(HttpStatusCode.Forbidden);
            using var body = JsonDocument.Parse(await denied.Content.ReadAsStringAsync());
            body.RootElement.GetProperty("code").GetString().Should().Be("Crest.Auth.Forbidden");
            body.RootElement.GetProperty("statusCode").GetInt32().Should().Be(403);
        }
    }

    [Fact]
    public async Task Tenant_principal_without_tenant_header_can_read_health_but_not_tickets()
    {
        var userId = await CreateUserAsync(HostTenantId, roleName: null);
        await ChangeUserGrantAsync(userId, HelpdeskPermissions.Tickets.Search, grant: true);
        var (client, _) = await CreateAuthenticatedClientAsync(UserName(userId), PlainPassword, HostTenantId);
        using (client)
        {
            using var admitted = await client.GetAsync("/api/ticket/all");
            admitted.StatusCode.Should().Be(HttpStatusCode.OK);

            client.DefaultRequestHeaders.Remove("X-Tenant-Id");
            using var health = await client.GetAsync("/health");
            health.StatusCode.Should().Be(HttpStatusCode.OK);
            using var denied = await client.GetAsync("/api/ticket/all");
            denied.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Canonical_guid_grants_are_the_only_evaluated_spelling_and_revoke_removes_only_canonical_rows(
        bool includeCanonical)
    {
        var userId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var foreignTenant = new TenantId(Guid.NewGuid().ToString("D"));
        var request = new PermissionGrantInfo
        {
            // 授予准入只接受目录中已定义的权限；拼写规范性与历史行语义用直接写入的行来验证。
            PermissionName = new PermissionName(HelpdeskPermissions.Tickets.Search),
            Subject = SubjectRef.ForUser(new SubjectId(userId.ToString("D"))),
            Scope = PermissionGrantScope.Tenant,
            TenantId = new TenantId(tenantId.ToString("D"))
        };
        var canonicalTenantSpelling = request.TenantId!.Value.RequireValue();
        var tenantSpellingOnlyPermission = request.PermissionName.RequireValue() + ".TenantSpellingOnly";
        var permissionSpellingOnlyName = " " + request.PermissionName.RequireValue() + ".PermissionSpellingOnly";
        var globalWithTenantPermission = request.PermissionName.RequireValue() + ".GlobalScopeWithTenant";
        var storedRows = new List<PermissionGrant>
        {
            Grant(userId.ToString("D").ToUpperInvariant(), tenantId.ToString("D").ToUpperInvariant()),
            Grant(userId.ToString("N"), tenantId.ToString("N")),
            Grant(userId.ToString("X").Replace(",", ", ", StringComparison.Ordinal),
                tenantId.ToString("X").Replace(",", ", ", StringComparison.Ordinal)),
            // Only the tenant column deviates: evaluation must not canonicalize it into visibility.
            Grant(request.Subject.CanonicalKey, tenantId.ToString("D").ToUpperInvariant(),
                tenantSpellingOnlyPermission),
            // Only the permission column deviates: a visible-but-unrevokable row would break symmetry.
            Grant(request.Subject.CanonicalKey, canonicalTenantSpelling, permissionSpellingOnlyName),
        };
        var globalWithTenant = Grant(
            request.Subject.CanonicalKey, canonicalTenantSpelling, globalWithTenantPermission);
        globalWithTenant.Scope = PermissionGrantScope.Global;
        storedRows.Add(globalWithTenant);
        if (includeCanonical)
        {
            storedRows.Add(Grant(request.Subject.CanonicalKey, canonicalTenantSpelling));
        }
        var foreign = Grant(request.Subject.CanonicalKey, foreignTenant.RequireValue());

        using (var scope = Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HelpdeskDbContext>();
            db.PermissionGrants.AddRange(storedRows);
            db.PermissionGrants.Add(foreign);
            await db.SaveChangesAsync();
        }

        using (var scope = Factory.Services.CreateScope())
        {
            var manager = scope.ServiceProvider.GetRequiredService<IPermissionGrantManager>();
            var repository = scope.ServiceProvider.GetRequiredService<IPermissionGrantRepository>();
            var effective = await manager.GetEffectivePermissionsAsync(
                request.Subject.UserSubject, Array.Empty<RoleId>(), request.TenantId);
            if (includeCanonical)
            {
                effective.Should().Equal(request.PermissionName);
            }
            else
            {
                effective.Should().BeEmpty("only the canonical spelling is authorization truth");
            }

            (await manager.GetEffectivePermissionsAsync(
                    request.Subject.UserSubject, Array.Empty<RoleId>(), new TenantId(Guid.NewGuid().ToString("D"))))
                .Should().BeEmpty();

            await manager.GrantAsync(request);
            var tenantRows = await repository.GetListByTenantIdAsync(request.TenantId!.Value);
            tenantRows.Should().ContainSingle(row =>
                    row.ProviderType == request.Subject.Kind &&
                    row.ProviderKey == request.Subject.CanonicalKey)
                .Which.PermissionName.Should().Be(request.PermissionName.RequireValue(),
                    "the grant stays idempotent on the canonical spelling");

            await manager.RevokeAsync(request);
            await manager.RevokeAsync(request);
        }

        using var reader = Factory.Services.CreateScope();
        var independentManager = reader.ServiceProvider.GetRequiredService<IPermissionGrantManager>();
        (await independentManager.GetEffectivePermissionsAsync(
                request.Subject.UserSubject, Array.Empty<RoleId>(), request.TenantId))
            .Should().BeEmpty();
        (await independentManager.GetEffectivePermissionsAsync(
                request.Subject.UserSubject, Array.Empty<RoleId>(), foreignTenant))
            .Should().Equal(request.PermissionName);
        var independentRepository = reader.ServiceProvider.GetRequiredService<IPermissionGrantRepository>();
        (await independentRepository.GetListBySubjectAsync(request.Subject))
            .Should().ContainSingle().Which.Id.Should().Be(foreign.Id);

        PermissionGrant Grant(string key, string tenant, string? permissionName = null)
        {
            var grant = new PermissionGrant(
                Guid.NewGuid(), request.PermissionName, request.Subject, request.Scope, request.TenantId);
            // Simulates a row persisted before canonicalization: raw spellings survive as-is.
            grant.ProviderKey = key;
            grant.TenantId = tenant;
            if (permissionName is not null)
            {
                grant.PermissionName = permissionName;
            }

            return grant;
        }
    }

    [Fact]
    public async Task Agent_read_requires_its_declared_permission()
    {
        var adminId = await HostUserIdAsync();
        var userId = await CreateUserAsync(HostTenantId, roleName: null);
        var (client, _) = await CreateAuthenticatedClientAsync(UserName(userId), PlainPassword, HostTenantId);
        var path = $"/api/agent/{adminId}";

        await AssertForbiddenAsync(await client.GetAsync(path), HelpdeskPermissions.Agents.Get);
        await ChangeUserGrantAsync(userId, HelpdeskPermissions.Agents.Get, grant: true);
        (await client.GetAsync(path)).StatusCode.Should().Be(HttpStatusCode.OK);
        await ChangeUserGrantAsync(userId, HelpdeskPermissions.Agents.Get, grant: false);
        await AssertForbiddenAsync(await client.GetAsync(path), HelpdeskPermissions.Agents.Get);
    }

    [Fact]
    public async Task Agent_create_requires_both_declared_permissions_before_the_endpoint_runs()
    {
        var missingUserManagement = await CreateUserAsync(HostTenantId, roleName: null);
        await ChangeUserGrantAsync(missingUserManagement, HelpdeskPermissions.Agents.Create, grant: true);
        var (createClient, _) = await CreateAuthenticatedClientAsync(UserName(missingUserManagement), PlainPassword, HostTenantId);

        await AssertForbiddenAsync(await PostAsync(createClient, "/api/agent", new
        {
            userName = "missing_users_manage_" + Guid.NewGuid().ToString("N")[..10],
            email = "missing-users-manage@helpdesk.test",
            password = PlainPassword,
        }), IdentityManagementPermissions.UsersManage);

        var missingAgentCreate = await CreateUserAsync(HostTenantId, roleName: null);
        await ChangeUserGrantAsync(missingAgentCreate, IdentityManagementPermissions.UsersManage, grant: true);
        var (usersClient, _) = await CreateAuthenticatedClientAsync(UserName(missingAgentCreate), PlainPassword, HostTenantId);

        await AssertForbiddenAsync(await PostAsync(usersClient, "/api/agent", new
        {
            userName = "missing_agent_create_" + Guid.NewGuid().ToString("N")[..10],
            email = "missing-agent-create@helpdesk.test",
            password = PlainPassword,
        }), HelpdeskPermissions.Agents.Create);
    }

    [Fact]
    public async Task Agent_deactivate_requires_both_business_and_identity_management_permissions()
    {
        var agentId = await CreateUserAsync(HostTenantId, roleName: null);
        var userId = await CreateUserAsync(HostTenantId, roleName: null);
        await ChangeUserGrantAsync(userId, HelpdeskPermissions.Agents.Update, grant: true);
        var (client, _) = await CreateAuthenticatedClientAsync(UserName(userId), PlainPassword, HostTenantId);

        await AssertForbiddenAsync(await client.GetAsync($"/api/agent/deactivate?id={agentId}"),
            IdentityManagementPermissions.UsersManage);
        await ChangeUserGrantAsync(userId, IdentityManagementPermissions.UsersManage, grant: true);
        (await client.GetAsync($"/api/agent/deactivate?id={agentId}")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Agent_deactivate_cannot_mutate_a_super_admin_without_the_super_admin_permission()
    {
        var superAdminId = await HostUserIdAsync();
        var userId = await CreateUserAsync(HostTenantId, roleName: null);
        await ChangeUserGrantAsync(userId, HelpdeskPermissions.Agents.Update, grant: true);
        await ChangeUserGrantAsync(userId, IdentityManagementPermissions.UsersManage, grant: true);
        var (client, _) = await CreateAuthenticatedClientAsync(UserName(userId), PlainPassword, HostTenantId);

        var response = await client.GetAsync($"/api/agent/deactivate?id={superAdminId}");
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync());
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HelpdeskDbContext>();
        (await db.Users.AsNoTracking().SingleAsync(user => user.Id == superAdminId)).IsActive.Should().BeTrue();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Administrators")]
    public async Task Agent_create_without_user_management_cannot_create_an_identity(string? role)
    {
        var userId = await CreateUserAsync(HostTenantId, roleName: null);
        await ChangeUserGrantAsync(userId, HelpdeskPermissions.Agents.Create, grant: true);
        var (client, _) = await CreateAuthenticatedClientAsync(UserName(userId), PlainPassword, HostTenantId);
        var userName = "escalation_" + Guid.NewGuid().ToString("N")[..10];

        var response = await PostAsync(client, "/api/agent", new
        {
            userName,
            email = $"{userName}@helpdesk.test",
            password = PlainPassword,
            role,
        });

        await AssertForbiddenAsync(response, IdentityManagementPermissions.UsersManage);
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HelpdeskDbContext>();
        (await db.Users.AnyAsync(user => user.UserName == userName)).Should().BeFalse();
    }

    [Theory]
    [InlineData("customer")]
    [InlineData("category")]
    [InlineData("knowledge-base")]
    [InlineData("agent")]
    public async Task Query_permission_cannot_execute_business_writes(string area)
    {
        var userId = await CreateUserAsync(HostTenantId, roleName: null);
        var (client, _) = await CreateAuthenticatedClientAsync(UserName(userId), PlainPassword, HostTenantId);
        var (path, queryPermission, writePermission, assertUnchanged) = await SeedWriteTargetAsync(area);
        await ChangeUserGrantAsync(userId, queryPermission, grant: true);

        await AssertForbiddenAsync(await client.GetAsync(path), writePermission);
        await assertUnchanged();
    }

    [Fact]
    public async Task Knowledge_base_view_increment_does_not_expose_or_mutate_unpublished_articles()
    {
        var articleId = Guid.NewGuid();
        using (var scope = Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HelpdeskDbContext>();
            db.KnowledgeBaseArticles.Add(new KnowledgeBaseArticle(
                articleId, "Unpublished permission article", "Unpublished body"));
            await db.SaveChangesAsync();
        }

        var userId = await CreateUserAsync(HostTenantId, roleName: null);
        await ChangeUserGrantAsync(userId, HelpdeskPermissions.KnowledgeBase.Search, grant: true);
        var (client, _) = await CreateAuthenticatedClientAsync(UserName(userId), PlainPassword, HostTenantId);

        var response = await client.GetAsync($"/api/knowledge-base/increment-view-count?id={articleId}");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        using var verification = Factory.Services.CreateScope();
        var persisted = await verification.ServiceProvider.GetRequiredService<HelpdeskDbContext>()
            .KnowledgeBaseArticles.AsNoTracking().SingleAsync(article => article.Id == articleId);
        persisted.ViewCount.Should().Be(0);
    }

    [Fact]
    public async Task Administrator_role_has_tenant_scoped_business_grants_and_revocation_is_effective()
    {
        var hostTenantId = (await HostTenantIdAsync()).ToString();
        var grants = await PermissionGrantsForRoleAsync("Administrators", hostTenantId);
        grants.Select(grant => grant.PermissionName).Should().Contain(HelpdeskPermissions.AdministratorPermissions);
        grants.Should().OnlyContain(grant => grant.Scope == PermissionGrantScope.Tenant && grant.TenantId == hostTenantId);

        var userId = await CreateUserAsync(HostTenantId, "Administrators");
        var (client, _) = await CreateAuthenticatedClientAsync(UserName(userId), PlainPassword, HostTenantId);
        (await client.GetAsync("/api/ticket/all")).StatusCode.Should().Be(HttpStatusCode.OK);

        await ChangeRoleGrantAsync("Administrators", hostTenantId, HelpdeskPermissions.Tickets.Search, grant: false);
        try
        {
            await AssertForbiddenAsync(await client.GetAsync("/api/ticket/all"), HelpdeskPermissions.Tickets.Search);
        }
        finally
        {
            await ChangeRoleGrantAsync("Administrators", hostTenantId, HelpdeskPermissions.Tickets.Search, grant: true);
        }
    }

    [Fact]
    public async Task Default_permission_seeding_does_not_restore_a_revoked_grant()
    {
        var hostTenantId = (await HostTenantIdAsync()).ToString();
        await ChangeRoleGrantAsync("Administrators", hostTenantId, HelpdeskPermissions.Tickets.Search, grant: false);
        try
        {
            using (var scope = Factory.Services.CreateScope())
            {
                var seeder = scope.ServiceProvider.GetServices<CrestCreates.MultiTenancy.Abstract.IDataSeeder>()
                    .OfType<HelpdeskPermissionSeeder>().Single();
                await seeder.SeedAsync();
            }

            var grants = await PermissionGrantsForRoleAsync("Administrators", hostTenantId);
            grants.Should().NotContain(grant => grant.PermissionName == HelpdeskPermissions.Tickets.Search);
        }
        finally
        {
            await ChangeRoleGrantAsync("Administrators", hostTenantId, HelpdeskPermissions.Tickets.Search, grant: true);
        }
    }

    [Fact]
    public async Task Legacy_upgrade_preserves_all_revoked_baseline_grants_without_restoring_them()
    {
        await WaitForPermissionSeedAsync();
        var hostTenantId = (await HostTenantIdAsync()).ToString();
        using (var scope = Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HelpdeskDbContext>();
            db.SettingValues.RemoveRange(db.SettingValues.Where(value =>
                value.Name == HelpdeskPermissionDefaults.HostStateKey ||
                value.Name == HelpdeskPermissionDefaults.InstallationStateKey));
            db.SettingValues.Add(new SettingValue(
                Guid.NewGuid(), HelpdeskPermissionDefaults.InstallationStateKey,
                SettingScope.Global, string.Empty, HelpdeskPermissionDefaults.ExistingInstallationState, false));
            await db.SaveChangesAsync();
        }

        await ChangeRoleGrantAsync("Administrators", hostTenantId, HelpdeskPermissions.Tickets.Search, grant: false);
        await ChangeRoleGrantAsync("Administrators", hostTenantId, HelpdeskPermissions.Dashboard.Search, grant: false);
        try
        {
            using (var scope = Factory.Services.CreateScope())
            {
                var seeder = scope.ServiceProvider.GetServices<CrestCreates.MultiTenancy.Abstract.IDataSeeder>()
                    .OfType<HelpdeskPermissionSeeder>().Single();
                await seeder.SeedAsync();
            }

            var grants = await PermissionGrantsForRoleAsync("Administrators", hostTenantId);
            grants.Should().NotContain(grant => grant.PermissionName == HelpdeskPermissions.Tickets.Search);
            grants.Should().NotContain(grant => grant.PermissionName == HelpdeskPermissions.Dashboard.Search);
            grants.Should().Contain(grant => grant.PermissionName == HelpdeskPermissions.Categories.Search);
        }
        finally
        {
            await ChangeRoleGrantAsync("Administrators", hostTenantId, HelpdeskPermissions.Tickets.Search, grant: true);
            await ChangeRoleGrantAsync("Administrators", hostTenantId, HelpdeskPermissions.Dashboard.Search, grant: true);
        }
    }

    [Fact]
    public async Task Host_upgrade_after_state_key_rotation_does_not_restore_a_revoked_portal_grant()
    {
        await WaitForPermissionSeedAsync();
        var hostTenantGuid = await HostTenantIdAsync();
        var hostTenantId = hostTenantGuid.ToString();
        await ChangePortalGrantAsync(HelpdeskPermissions.CustomerPortal.Search, grant: false);
        try
        {
            using (var scope = Factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<HelpdeskDbContext>();
                db.SettingValues.RemoveRange(db.SettingValues.Where(value =>
                    value.Name == HelpdeskPermissionDefaults.HostStateKey ||
                    value.Name == HelpdeskPermissionDefaults.BuildPortalStateKey(hostTenantGuid)));
                await db.SaveChangesAsync();
                var seeder = scope.ServiceProvider.GetServices<CrestCreates.MultiTenancy.Abstract.IDataSeeder>()
                    .OfType<HelpdeskPermissionSeeder>().Single();
                await seeder.SeedAsync();
            }

            IReadOnlyList<PermissionName> permissions;
            using (var storeScope = Factory.Services.CreateScope())
            {
                permissions = await storeScope.ServiceProvider.GetRequiredService<IPermissionGrantStore>()
                    .GetGrantedPermissionsAsync(
                        SubjectRef.ForProviderRole(
                            ProviderRoleKey.Parse(HelpdeskPermissions.CustomerPortal.ApiKeyGrantRoleName)),
                        new TenantId(hostTenantId));
            }
            permissions.Should().NotContain(HelpdeskPermissions.CustomerPortal.Search);
            permissions.Should().Contain(HelpdeskPermissions.CustomerPortal.Create);
        }
        finally
        {
            await ChangePortalGrantAsync(HelpdeskPermissions.CustomerPortal.Search, grant: true);
        }
    }

    [Fact]
    public async Task Same_role_name_in_another_tenant_does_not_inherit_host_grants()
    {
        var tenantName = "perm_" + Guid.NewGuid().ToString("N")[..12];
        var tenantId = await CreateTenantAsync(tenantName);
        var userId = await CreateUserAsync(tenantName, "Administrators");
        var (client, _) = await CreateAuthenticatedClientAsync(UserName(userId), PlainPassword, tenantName);

        await AssertForbiddenAsync(await client.GetAsync("/api/ticket/all"), HelpdeskPermissions.Tickets.Search);

        var hostUserId = await CreateUserAsync(HostTenantId, "Administrators");
        var (hostClient, _) = await CreateAuthenticatedClientAsync(UserName(hostUserId), PlainPassword, HostTenantId);
        hostClient.DefaultRequestHeaders.Remove("X-Tenant-Id");
        hostClient.DefaultRequestHeaders.Add("X-Tenant-Id", tenantName);
        var crossTenant = await hostClient.GetAsync("/api/ticket/all");
        crossTenant.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        using var document = JsonDocument.Parse(await crossTenant.Content.ReadAsStringAsync());
        document.RootElement.GetProperty("Message").GetString().Should().Be("当前用户无权访问该租户上下文");
    }

    [Fact]
    public async Task Customer_api_key_uses_the_customer_role_and_cannot_cross_tenants()
    {
        var tenantName = "portal_" + Guid.NewGuid().ToString("N")[..10];
        await CreateTenantAsync(tenantName);
        var (customerId, apiKey) = await CreateCustomerAsync(HostTenantId, "Host Portal Customer");
        using (var scope = Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HelpdeskDbContext>();
            db.Tickets.Add(new Ticket(Guid.NewGuid(), "Host portal private ticket", "Private body",
                TicketPriority.Medium, TicketType.Incident, customerId));
            await db.SaveChangesAsync();
        }

        var hostTenantId = (await HostTenantIdAsync()).ToString();
        IReadOnlyList<PermissionName> portalPermissions;
        using (var storeScope = Factory.Services.CreateScope())
        {
            portalPermissions = await storeScope.ServiceProvider
                .GetRequiredService<CrestCreates.Authorization.Abstractions.IPermissionGrantStore>()
                .GetGrantedPermissionsAsync(
                    SubjectRef.ForProviderRole(
                        ProviderRoleKey.Parse(HelpdeskPermissions.CustomerPortal.ApiKeyGrantRoleName)),
                    new TenantId(hostTenantId));
        }
        portalPermissions.Should().Contain(HelpdeskPermissions.CustomerPortal.Search);
        portalPermissions.Should().Contain(HelpdeskPermissions.CustomerPortal.Create);

        using (var scope = Factory.Services.CreateScope())
        {
            using var tenantFrame = await scope.ServiceProvider.GetRequiredService<ICurrentTenant>().ChangeAsync(hostTenantId);
            var context = new Microsoft.AspNetCore.Http.DefaultHttpContext { RequestServices = scope.ServiceProvider };
            context.Request.Path = "/api/customer-portal/my-tickets";
            context.Request.Headers["X-Customer-Key"] = apiKey;
            var authentication = await scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Authentication.IAuthenticationService>()
                .AuthenticateAsync(context, "Helpdesk");
            authentication.Succeeded.Should().BeTrue();
            authentication.Principal!.IsInRole(HelpdeskPermissions.CustomerPortal.ApiKeyRoleName).Should().BeTrue();

            var principalAccessor = scope.ServiceProvider.GetRequiredService<ICurrentPrincipalAccessor>();
            using var principalChange = principalAccessor.Change(authentication.Principal!);
            var resolution = await scope.ServiceProvider
                .GetRequiredService<IExecutionFrameResolver>()
                .ResolveAsync(ExecutionFrameResolutionContext.Default);
            resolution.Succeeded.Should().BeTrue(
                "an authentication-provider subject is admitted without a directory identity record");
            var frame = resolution.Frame!;
            frame.AuthenticationProvider.Should().Be(HelpdeskPermissions.CustomerPortal.ApiKeyProviderName);
            frame.IsSuperAdmin.Should().BeFalse();

            using var frameChange = scope.ServiceProvider.GetRequiredService<IExecutionFrameAccessor>().Change(frame);
            var checker = scope.ServiceProvider.GetRequiredService<IPermissionChecker>();
            (await checker.IsGrantedAsync(HelpdeskPermissions.CustomerPortal.Search)).Should().BeTrue();
        }

        var client = CreateTenantClient(HostTenantId);
        client.DefaultRequestHeaders.Add("X-Customer-Key", apiKey);
        var ownTickets = await client.GetAsync("/api/customer-portal/my-tickets");
        ownTickets.StatusCode.Should().Be(HttpStatusCode.OK, await ownTickets.Content.ReadAsStringAsync());
        (await ownTickets.Content.ReadAsStringAsync()).Should().Contain("Host portal private ticket");

        var (otherCustomerId, _) = await CreateCustomerAsync(HostTenantId, "Other Portal Customer");
        var created = await PostAsync(client, "/api/customer-portal/create-ticket", new
        {
            title = "Portal created ticket",
            description = "Created through the customer portal with a forged customer id.",
            priority = 2,
            type = 2,
            customerId = otherCustomerId,
        });
        created.StatusCode.Should().Be(HttpStatusCode.OK, await created.Content.ReadAsStringAsync());
        using (var createdDocument = JsonDocument.Parse(await created.Content.ReadAsStringAsync()))
        {
            createdDocument.RootElement.GetProperty("data").GetProperty("customerId").GetGuid()
                .Should().Be(customerId, "the authenticated customer must override any customer id in the body");
        }

        client.DefaultRequestHeaders.Remove("X-Tenant-Id");
        client.DefaultRequestHeaders.Add("X-Tenant-Id", tenantName);
        var crossTenant = await client.GetAsync("/api/customer-portal/my-tickets");
        crossTenant.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        using var crossTenantDocument = JsonDocument.Parse(await crossTenant.Content.ReadAsStringAsync());
        crossTenantDocument.RootElement.GetProperty("Message").GetString().Should().Be("当前用户无权访问该租户上下文");
    }

    [Fact]
    public async Task Customer_api_key_does_not_authenticate_staff_endpoints_or_inherit_identity_grants()
    {
        var hostTenantId = (await HostTenantIdAsync()).ToString();
        await CreateUserAsync(HostTenantId, HelpdeskPermissions.CustomerPortal.ApiKeyGrantRoleName, createRoleIfMissing: true);
        await ChangeRoleGrantAsync(HelpdeskPermissions.CustomerPortal.ApiKeyGrantRoleName, hostTenantId,
            HelpdeskPermissions.Tickets.Search, grant: true);
        var customerId = Guid.Empty;
        try
        {
            var (createdCustomerId, apiKey) = await CreateCustomerAsync(HostTenantId, "Isolated API Key Customer");
            customerId = createdCustomerId;
            await ChangeUserGrantAsync(customerId.ToString(), HelpdeskPermissions.Tickets.Search, grant: true);
            var client = CreateTenantClient(HostTenantId);
            client.DefaultRequestHeaders.Add("X-Customer-Key", apiKey);

            (await client.GetAsync("/api/ticket/all")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

            const string authorizationPath = "/connect/authorize?client_id=test-client&response_type=code&redirect_uri=https%3A%2F%2Flocalhost%2Fcallback&scope=openid";
            using var anonymousClient = CreateTenantClient(HostTenantId);
            var anonymousAuthorization = await anonymousClient.GetAsync(authorizationPath);
            var customerAuthorization = await client.GetAsync(authorizationPath);
            var anonymousBody = await anonymousAuthorization.Content.ReadAsStringAsync();
            var customerBody = await customerAuthorization.Content.ReadAsStringAsync();
            anonymousAuthorization.StatusCode.Should().Be(HttpStatusCode.Unauthorized, anonymousBody);
            customerAuthorization.StatusCode.Should().Be(HttpStatusCode.Unauthorized, customerBody);
            customerBody.Should().Be(anonymousBody);
        }
        finally
        {
            if (customerId != Guid.Empty)
            {
                await ChangeUserGrantAsync(customerId.ToString(), HelpdeskPermissions.Tickets.Search, grant: false);
            }

            await ChangeRoleGrantAsync(HelpdeskPermissions.CustomerPortal.ApiKeyGrantRoleName, hostTenantId,
                HelpdeskPermissions.Tickets.Search, grant: false);
        }
    }

    [Fact]
    public async Task Customer_portal_role_revocation_is_visible_on_the_next_request()
    {
        var (_, apiKey) = await CreateCustomerAsync(HostTenantId, "Portal Revocation Customer");
        var client = CreateTenantClient(HostTenantId);
        client.DefaultRequestHeaders.Add("X-Customer-Key", apiKey);
        (await client.GetAsync("/api/customer-portal/my-tickets")).StatusCode.Should().Be(HttpStatusCode.OK);

        await ChangePortalGrantAsync(HelpdeskPermissions.CustomerPortal.Search, grant: false);
        try
        {
            await AssertForbiddenAsync(await client.GetAsync("/api/customer-portal/my-tickets"),
                HelpdeskPermissions.CustomerPortal.Search);
        }
        finally
        {
            await ChangePortalGrantAsync(HelpdeskPermissions.CustomerPortal.Search, grant: true);
        }
    }

    [Fact]
    public async Task Tenant_admin_can_manage_authentication_provider_role_grants_without_an_identity_role()
    {
        var tenantName = "provider_grants_" + Guid.NewGuid().ToString("N")[..10];
        var tenantId = await CreateTenantAsync(tenantName);
        var userId = await CreateUserAsync(tenantName, "Administrators");
        await ChangeUserGrantAsync(userId, PlatformHttpPermissions.PermissionGrants.Manage, grant: true);
        await ChangeUserGrantAsync(userId, PlatformHttpPermissions.PermissionGrants.Read, grant: true);
        var (client, _) = await CreateAuthenticatedClientAsync(UserName(userId), PlainPassword, tenantName);
        var path = $"/api/permission-grants/authentication-provider-role/{Uri.EscapeDataString("CustomerApiKey:TenantPortal")}";
        var payload = new
        {
            PermissionName = HelpdeskPermissions.CustomerPortal.Search,
            Scope = PermissionGrantScope.Tenant,
            TenantId = tenantId.ToString(),
        };

        var granted = await PostAsync(client, path, payload);
        granted.StatusCode.Should().Be(HttpStatusCode.OK, await granted.Content.ReadAsStringAsync());
        var grantedList = await client.GetAsync(path);
        grantedList.StatusCode.Should().Be(HttpStatusCode.OK, await grantedList.Content.ReadAsStringAsync());
        (await grantedList.Content.ReadAsStringAsync()).Should().Contain(tenantId.ToString())
            .And.Contain(HelpdeskPermissions.CustomerPortal.Search);
        using var request = new HttpRequestMessage(HttpMethod.Delete, path)
        {
            Content = JsonContent.Create(payload),
        };
        var revoked = await client.SendAsync(request);
        revoked.StatusCode.Should().Be(HttpStatusCode.OK, await revoked.Content.ReadAsStringAsync());
        var revokedList = await client.GetAsync(path);
        revokedList.StatusCode.Should().Be(HttpStatusCode.OK, await revokedList.Content.ReadAsStringAsync());
        (await revokedList.Content.ReadAsStringAsync()).Should().NotContain(HelpdeskPermissions.CustomerPortal.Search);

        var otherTenantId = await CreateTenantAsync("provider_other_" + Guid.NewGuid().ToString("N")[..10]);
        using var managerScope = Factory.Services.CreateScope();
        var manager = managerScope.ServiceProvider.GetRequiredService<IPermissionGrantManager>();
        await manager.GrantAsync(new PermissionGrantInfo
        {
            PermissionName = new PermissionName(HelpdeskPermissions.CustomerPortal.Create),
            Subject = SubjectRef.ForProviderRole(ProviderRoleKey.Parse("CustomerApiKey:TenantPortal")),
            Scope = PermissionGrantScope.Tenant,
            TenantId = new TenantId(otherTenantId.ToString()),
        });
        try
        {
            var listed = await client.GetAsync(path);
            listed.StatusCode.Should().Be(HttpStatusCode.OK, await listed.Content.ReadAsStringAsync());
            (await listed.Content.ReadAsStringAsync()).Should().NotContain(otherTenantId.ToString())
                .And.NotContain(HelpdeskPermissions.CustomerPortal.Create);
        }
        finally
        {
            await manager.RevokeAsync(new PermissionGrantInfo
            {
                PermissionName = new PermissionName(HelpdeskPermissions.CustomerPortal.Create),
                Subject = SubjectRef.ForProviderRole(ProviderRoleKey.Parse("CustomerApiKey:TenantPortal")),
                Scope = PermissionGrantScope.Tenant,
                TenantId = new TenantId(otherTenantId.ToString()),
            });
        }
    }

    [Fact]
    public async Task Portal_seeding_does_not_treat_an_identity_role_grant_as_a_provider_role_grant()
    {
        await WaitForPermissionSeedAsync();
        var hostTenantGuid = await HostTenantIdAsync();
        await ChangeRoleGrantAsync(HelpdeskPermissions.CustomerPortal.ApiKeyGrantRoleName, null,
            HelpdeskPermissions.CustomerPortal.Create, grant: true);
        try
        {
            using (var scope = Factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<HelpdeskDbContext>();
                var repository = scope.ServiceProvider
                    .GetRequiredService<CrestCreates.Domain.Repositories.Permission.IPermissionGrantRepository>();
                var portalSubject = SubjectRef.ForProviderRole(
                    ProviderRoleKey.Parse(HelpdeskPermissions.CustomerPortal.ApiKeyGrantRoleName));
                var portalTenant = new TenantId(hostTenantGuid.ToString());
                var provenanceNames = new[]
                {
                    HelpdeskPermissionDefaults.BuildGrantProvenanceName(portalSubject, PermissionGrantScope.Tenant,
                        portalTenant, new PermissionName(HelpdeskPermissions.CustomerPortal.Create)),
                    HelpdeskPermissionDefaults.BuildGrantProvenanceName(portalSubject, PermissionGrantScope.Tenant,
                        portalTenant, new PermissionName(HelpdeskPermissions.CustomerPortal.Search)),
                };
                db.SettingValues.RemoveRange(db.SettingValues.Where(value =>
                    value.Name == HelpdeskPermissionDefaults.BuildPortalStateKey(hostTenantGuid) ||
                    provenanceNames.Contains(value.Name)));
                db.PermissionGrants.RemoveRange(db.PermissionGrants.Where(grant =>
                    grant.ProviderType == PermissionGrantProviderType.AuthenticationProviderRole));
                await db.SaveChangesAsync();
                await HelpdeskPermissionDefaults.EnsurePortalGrantsAsync(
                    db, repository, hostTenantGuid, CancellationToken.None);
            }

            IReadOnlyList<PermissionName> permissions;
            using (var storeScope = Factory.Services.CreateScope())
            {
                permissions = await storeScope.ServiceProvider.GetRequiredService<IPermissionGrantStore>()
                    .GetGrantedPermissionsAsync(
                        SubjectRef.ForProviderRole(
                            ProviderRoleKey.Parse(HelpdeskPermissions.CustomerPortal.ApiKeyGrantRoleName)),
                        new TenantId(hostTenantGuid.ToString()));
            }
            permissions.Select(permission => permission.RequireValue()).Should().BeEquivalentTo(new[]
            {
                HelpdeskPermissions.CustomerPortal.Create,
                HelpdeskPermissions.CustomerPortal.Search,
            });
        }
        finally
        {
            await ChangeRoleGrantAsync(HelpdeskPermissions.CustomerPortal.ApiKeyGrantRoleName, null,
                HelpdeskPermissions.CustomerPortal.Create, grant: false);
        }
    }

    [Fact]
    public async Task Tenant_portal_contributor_does_not_restore_a_revoked_portal_grant()
    {
        await WaitForPermissionSeedAsync();
        var tenantId = await CreateTenantAsync("shared_portal_" + Guid.NewGuid().ToString("N")[..10]);
        var contributor = new HelpdeskTenantPortalGrantContributor(Factory.Services);
        var context = new TenantInitializationContext
        {
            TenantId = tenantId,
            TenantName = "shared-portal",
            ConnectionString = Factory.ConnectionString,
            CorrelationId = Guid.NewGuid().ToString(),
        };
        (await contributor.SeedAsync(context)).Success.Should().BeTrue();

        var portalSubject = SubjectRef.ForProviderRole(
            ProviderRoleKey.Parse(HelpdeskPermissions.CustomerPortal.ApiKeyGrantRoleName));
        var grantInfo = new PermissionGrantInfo
        {
            PermissionName = new PermissionName(HelpdeskPermissions.CustomerPortal.Search),
            Subject = portalSubject,
            Scope = PermissionGrantScope.Tenant,
            TenantId = new TenantId(tenantId.ToString()),
        };
        using var managerScope = Factory.Services.CreateScope();
        var manager = managerScope.ServiceProvider.GetRequiredService<IPermissionGrantManager>();
        await manager.RevokeAsync(grantInfo);
        try
        {
            using (var scope = Factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<HelpdeskDbContext>();
                db.SettingValues.RemoveRange(db.SettingValues.Where(value =>
                    value.Name == HelpdeskPermissionDefaults.BuildPortalStateKey(tenantId)));
                await db.SaveChangesAsync();
            }

            (await contributor.SeedAsync(context)).Success.Should().BeTrue();

            IReadOnlyList<PermissionName> permissions;
            using (var storeScope = Factory.Services.CreateScope())
            {
                permissions = await storeScope.ServiceProvider.GetRequiredService<IPermissionGrantStore>()
                    .GetGrantedPermissionsAsync(
                        portalSubject, new TenantId(tenantId.ToString()));
            }
            permissions.Should().NotContain(HelpdeskPermissions.CustomerPortal.Search);
            permissions.Should().Contain(HelpdeskPermissions.CustomerPortal.Create);
        }
        finally
        {
            await manager.GrantAsync(grantInfo);
        }
    }

    [Fact]
    public async Task Customer_portal_create_grant_and_revocation_are_independent_from_reads()
    {
        var (customerId, apiKey) = await CreateCustomerAsync(HostTenantId, "Portal Create Customer");
        var client = CreateTenantClient(HostTenantId);
        client.DefaultRequestHeaders.Add("X-Customer-Key", apiKey);
        var payload = new
        {
            title = "Portal permission ticket",
            description = "Ticket used to verify create permission revocation.",
            priority = 2,
            type = 2,
            customerId,
        };

        await ChangePortalGrantAsync(HelpdeskPermissions.CustomerPortal.Create, grant: false);
        try
        {
            await AssertForbiddenAsync(await PostAsync(client, "/api/customer-portal/create-ticket", payload),
                HelpdeskPermissions.CustomerPortal.Create);
            (await client.GetAsync("/api/customer-portal/my-tickets")).StatusCode.Should().Be(HttpStatusCode.OK);
        }
        finally
        {
            await ChangePortalGrantAsync(HelpdeskPermissions.CustomerPortal.Create, grant: true);
        }

        var created = await PostAsync(client, "/api/customer-portal/create-ticket", payload);
        created.StatusCode.Should().Be(HttpStatusCode.OK, await created.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Customer_portal_creates_a_ticket_without_a_customer_id_in_the_body()
    {
        var (customerId, apiKey) = await CreateCustomerAsync(HostTenantId, "Portal Derived Identity Customer");
        var client = CreateTenantClient(HostTenantId);
        client.DefaultRequestHeaders.Add("X-Customer-Key", apiKey);

        var response = await PostAsync(client, "/api/customer-portal/create-ticket", new
        {
            title = "Portal derived identity ticket",
            description = "The customer identity must come from the authenticated API key.",
            priority = 2,
            type = 2,
        });

        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        using var document = JsonDocument.Parse(body);
        document.RootElement.GetProperty("data").GetProperty("customerId").GetGuid().Should().Be(customerId);
    }

    [Fact]
    public async Task Business_write_grant_and_revocation_take_effect_on_the_next_request()
    {
        var categoryId = await SeedCategoryAsync();
        var userId = await CreateUserAsync(HostTenantId, roleName: null);
        var (client, _) = await CreateAuthenticatedClientAsync(UserName(userId), PlainPassword, HostTenantId);
        var path = $"/api/category/reorder?id={categoryId}&sortOrder=99";

        await AssertForbiddenAsync(await client.GetAsync(path), HelpdeskPermissions.Categories.Update);
        await ChangeUserGrantAsync(userId, HelpdeskPermissions.Categories.Update, grant: true);
        (await client.GetAsync(path)).StatusCode.Should().Be(HttpStatusCode.OK);
        await ChangeUserGrantAsync(userId, HelpdeskPermissions.Categories.Update, grant: false);
        await AssertForbiddenAsync(await client.GetAsync($"/api/category/reorder?id={categoryId}&sortOrder=100"),
            HelpdeskPermissions.Categories.Update);
        (await ReadCategorySortOrderAsync(categoryId)).Should().Be(99);
    }

    [Fact]
    public async Task Non_customer_with_customer_role_cannot_create_an_empty_customer_ticket()
    {
        var userId = await CreateUserAsync(HostTenantId, HelpdeskPermissions.CustomerPortal.ApiKeyRoleName,
            createRoleIfMissing: true);
        var (client, _) = await CreateAuthenticatedClientAsync(UserName(userId), PlainPassword, HostTenantId);

        var response = await PostAsync(client, "/api/customer-portal/create-ticket", new
        {
            title = "Forged portal ticket",
            description = "A non-customer principal must not create an empty customer ticket.",
            priority = 2,
            type = 2,
            customerId = Guid.NewGuid(),
        });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HelpdeskDbContext>();
        (await db.Tickets.CountAsync(ticket => ticket.CustomerId == Guid.Empty)).Should().Be(0);
    }

    [Fact]
    public void Every_declared_business_permission_is_registered()
    {
        var manager = Factory.Services.GetRequiredService<IPermissionDefinitionManager>();
        foreach (var permission in HelpdeskPermissions.AdministratorPermissions
                     .Append(HelpdeskPermissions.CustomerPortal.Create)
                     .Append(HelpdeskPermissions.CustomerPortal.Search))
        {
            manager.GetOrNull(permission).Should().NotBeNull(permission);
        }
    }

    private async Task<(string Path, string QueryPermission, string WritePermission, Func<Task> AssertUnchanged)>
        SeedWriteTargetAsync(string area)
    {
        var scopeFactory = Factory.Services.GetRequiredService<IServiceScopeFactory>();
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HelpdeskDbContext>();
        var tenantId = (await db.Tenants.AsNoTracking().SingleAsync(entry => entry.Name == HostTenantId)).Id;

        switch (area)
        {
            case "customer":
                var customer = new Customer(Guid.NewGuid(), "Permission Customer", "permission-customer@test.local", tenantId);
                db.Customers.Add(customer);
                await db.SaveChangesAsync();
                return ($"/api/customer/deactivate?id={customer.Id}", HelpdeskPermissions.Customers.Search,
                    HelpdeskPermissions.Customers.Update, async () =>
                    {
                        using var verification = scopeFactory.CreateScope();
                        var persisted = await verification.ServiceProvider.GetRequiredService<HelpdeskDbContext>()
                            .Customers.AsNoTracking().SingleAsync(entry => entry.Id == customer.Id);
                        persisted.IsActive.Should().BeTrue();
                    });
            case "category":
                var category = new Category(Guid.NewGuid(), "Permission Category", 7);
                db.Categories.Add(category);
                await db.SaveChangesAsync();
                return ($"/api/category/reorder?id={category.Id}&sortOrder=99", HelpdeskPermissions.Categories.Search,
                    HelpdeskPermissions.Categories.Update, async () =>
                    {
                        using var verification = scopeFactory.CreateScope();
                        var persisted = await verification.ServiceProvider.GetRequiredService<HelpdeskDbContext>()
                            .Categories.AsNoTracking().SingleAsync(entry => entry.Id == category.Id);
                        persisted.SortOrder.Should().Be(7);
                    });
            case "knowledge-base":
                var article = new KnowledgeBaseArticle(Guid.NewGuid(), "Permission Article", "Permission article body");
                db.KnowledgeBaseArticles.Add(article);
                await db.SaveChangesAsync();
                return ($"/api/knowledge-base/publish?id={article.Id}", HelpdeskPermissions.KnowledgeBase.Search,
                    HelpdeskPermissions.KnowledgeBase.Publish, async () =>
                    {
                        using var verification = scopeFactory.CreateScope();
                        var persisted = await verification.ServiceProvider.GetRequiredService<HelpdeskDbContext>()
                            .KnowledgeBaseArticles.AsNoTracking().SingleAsync(entry => entry.Id == article.Id);
                        persisted.IsPublished.Should().BeFalse();
                    });
            default:
                var agent = new User(Guid.NewGuid(), "perm_agent_" + Guid.NewGuid().ToString("N")[..8],
                    "perm-agent@test.local", tenantId.ToString()) { IsActive = true };
                db.Users.Add(agent);
                await db.SaveChangesAsync();
                return ($"/api/agent/deactivate?id={agent.Id}", "Ticket.Search",
                    HelpdeskPermissions.Agents.Update, async () =>
                    {
                        using var verification = scopeFactory.CreateScope();
                        var persisted = await verification.ServiceProvider.GetRequiredService<HelpdeskDbContext>()
                            .Users.AsNoTracking().SingleAsync(entry => entry.Id == agent.Id);
                        persisted.IsActive.Should().BeTrue();
                    });
        }
    }

    private async Task<string> CreateUserAsync(
        string tenantName,
        string? roleName,
        bool createRoleIfMissing = false)
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HelpdeskDbContext>();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
        var tenant = await db.Tenants.AsNoTracking().SingleAsync(entry => entry.Name == tenantName);
        var user = new User(Guid.NewGuid(), "perm_" + Guid.NewGuid().ToString("N")[..12],
            $"perm_{Guid.NewGuid():N}@helpdesk.test", tenant.Id.ToString())
        {
            PasswordHash = hasher.HashPassword(PlainPassword),
            IsActive = true,
            IsSuperAdmin = false,
            CreationTime = DateTime.UtcNow,
            LastPasswordChangeTime = DateTime.UtcNow,
        };
        db.Users.Add(user);
        if (roleName is not null)
        {
            var role = await db.Roles.FirstOrDefaultAsync(entry => entry.Name == roleName && entry.TenantId == tenant.Id.ToString());
            if (role is null)
            {
                if (!createRoleIfMissing)
                {
                    throw new InvalidOperationException($"Role '{roleName}' was not seeded for tenant '{tenantName}'.");
                }

                role = new Role(Guid.NewGuid(), roleName, tenant.Id.ToString())
                {
                    IsActive = true,
                    CreationTime = DateTime.UtcNow,
                };
                db.Roles.Add(role);
            }
            db.UserRoles.Add(new UserRole(Guid.NewGuid(), user.Id, role.Id, tenant.Id.ToString()));
        }
        await db.SaveChangesAsync();
        return user.Id.ToString();
    }

    private async Task<Guid> SeedCategoryAsync()
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HelpdeskDbContext>();
        var category = new Category(Guid.NewGuid(), "Write Permission Category", 7);
        db.Categories.Add(category);
        await db.SaveChangesAsync();
        return category.Id;
    }

    private async Task<int> ReadCategorySortOrderAsync(Guid categoryId)
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HelpdeskDbContext>();
        return (await db.Categories.AsNoTracking().SingleAsync(entry => entry.Id == categoryId)).SortOrder;
    }

    private async Task<(Guid Id, string ApiKey)> CreateCustomerAsync(string tenantName, string name)
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HelpdeskDbContext>();
        var tenantId = (await db.Tenants.AsNoTracking().SingleAsync(entry => entry.Name == tenantName)).Id;
        var customer = new Customer(Guid.NewGuid(), name, $"portal_{Guid.NewGuid():N}@helpdesk.test", tenantId);
        db.Customers.Add(customer);
        await db.SaveChangesAsync();
        return (customer.Id, customer.ApiKey!);
    }

    private async Task<Guid> CreateTenantAsync(string tenantName)
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HelpdeskDbContext>();
        var tenant = new Tenant(Guid.NewGuid(), tenantName)
        {
            IsActive = true,
            LifecycleState = TenantLifecycleState.Active,
            CreationTime = DateTime.UtcNow,
        };
        db.Tenants.Add(tenant);
        db.TenantConnectionStrings.Add(new TenantConnectionString(
            Guid.NewGuid(), tenant.Id, TenantConnectionString.DefaultName, Factory.ConnectionString));
        var role = new Role(Guid.NewGuid(), "Administrators", tenant.Id.ToString())
        {
            IsActive = true,
            CreationTime = DateTime.UtcNow,
        };
        db.Roles.Add(role);
        await db.SaveChangesAsync();
        return tenant.Id;
    }

    private async Task ChangeUserGrantAsync(string userId, string permission, bool grant)
    {
        using var managerScope = Factory.Services.CreateScope();
        var manager = managerScope.ServiceProvider.GetRequiredService<IPermissionGrantManager>();
        var info = new PermissionGrantInfo
        {
            PermissionName = new PermissionName(permission),
            Subject = SubjectRef.ForUser(userId),
            Scope = PermissionGrantScope.Global,
        };
        if (grant) await manager.GrantAsync(info);
        else await manager.RevokeAsync(info);
    }

    private async Task ChangePortalGrantAsync(string permission, bool grant)
    {
        var hostTenantId = (await HostTenantIdAsync()).ToString();
        var (client, _) = await CreateAuthenticatedAdminClientAsync();
        using var clientDisposable = client;
        var path = $"/api/permission-grants/authentication-provider-role/{Uri.EscapeDataString(HelpdeskPermissions.CustomerPortal.ApiKeyGrantRoleName)}";
        using var request = new HttpRequestMessage(
            grant ? HttpMethod.Post : HttpMethod.Delete,
            path)
        {
            Content = JsonContent.Create(new
            {
                PermissionName = permission,
                Scope = PermissionGrantScope.Tenant,
                TenantId = hostTenantId,
            }),
        };
        using var response = await client.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
    }

    private async Task ChangeRoleGrantAsync(string roleName, string? tenantId, string permission, bool grant)
    {
        var roleId = await EnsureRoleAsync(roleName, tenantId);
        using var managerScope = Factory.Services.CreateScope();
        var manager = managerScope.ServiceProvider.GetRequiredService<IPermissionGrantManager>();
        var info = new PermissionGrantInfo
        {
            PermissionName = new PermissionName(permission),
            Subject = SubjectRef.ForRole(roleId),
            Scope = tenantId is null ? PermissionGrantScope.Global : PermissionGrantScope.Tenant,
            TenantId = TenantId.From(tenantId),
        };
        if (grant) await manager.GrantAsync(info);
        else await manager.RevokeAsync(info);
    }

    private async Task<RoleId> EnsureRoleAsync(string roleName, string? tenantId)
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HelpdeskDbContext>();
        var roleTenantId = tenantId ?? (await db.Tenants.AsNoTracking()
            .SingleAsync(entry => entry.Name == HostTenantId)).Id.ToString();
        var role = await db.Roles.FirstOrDefaultAsync(entry =>
            entry.Name == roleName && entry.TenantId == roleTenantId);
        if (role is null)
        {
            role = new Role(Guid.NewGuid(), roleName, roleTenantId)
            {
                IsActive = true,
                CreationTime = DateTime.UtcNow,
            };
            db.Roles.Add(role);
            await db.SaveChangesAsync();
        }

        return new RoleId(role.Id);
    }

    private async Task<List<PermissionGrant>> PermissionGrantsForRoleAsync(string roleName, string tenantId)
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HelpdeskDbContext>();
        var role = await db.Roles.AsNoTracking().SingleOrDefaultAsync(entry =>
            entry.Name == roleName && entry.TenantId == tenantId);
        if (role is null)
        {
            return [];
        }

        var providerKey = role.Id.ToString("D");
        return await db.PermissionGrants.AsNoTracking().Where(grant =>
            grant.ProviderType == PermissionGrantProviderType.Role &&
            grant.ProviderKey == providerKey && grant.TenantId == tenantId).ToListAsync();
    }

    private async Task WaitForPermissionSeedAsync()
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < deadline)
        {
            using var scope = Factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<HelpdeskDbContext>();
            if (await db.SettingValues.AnyAsync(value => value.Name == HelpdeskPermissionDefaults.HostStateKey))
            {
                return;
            }

            await Task.Delay(100);
        }

        throw new TimeoutException("The host did not finish permission seeding within 30 seconds.");
    }

    private async Task<Guid> HostTenantIdAsync()
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HelpdeskDbContext>();
        return (await db.Tenants.AsNoTracking().SingleAsync(entry => entry.Name == HostTenantId)).Id;
    }

    private async Task<Guid> HostUserIdAsync()
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HelpdeskDbContext>();
        return (await db.Users.AsNoTracking().SingleAsync(entry => entry.UserName == AdminUserName && entry.IsSuperAdmin)).Id;
    }

    private string UserName(string userId)
    {
        using var scope = Factory.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<HelpdeskDbContext>().Users.AsNoTracking()
            .Single(entry => entry.Id == Guid.Parse(userId)).UserName!;
    }

    private static async Task AssertForbiddenAsync(HttpResponseMessage response, string permission)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, body);
        using var document = JsonDocument.Parse(body);
        document.RootElement.GetProperty("code").GetString().Should().Be("Crest.Auth.Forbidden", body);
        document.RootElement.GetProperty("details").ToString().Should().Contain(permission, body);
    }
}
