using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using CrestCreates.Application.Contracts.DTOs.Organization;
using CrestCreates.Application.Contracts.DTOs.Permissions;
using CrestCreates.Application.Contracts.DTOs.Tenants;
using CrestCreates.DynamicApi;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace CrestCreates.IntegrationTests;

/// <summary>
/// P1.2 acceptance matrix: anonymous denial, permission denial, direct user grant, immediate
/// revocation, expired grants, effective-permission explanation, and dual-tenant isolation
/// including cross-tenant admission and grant-target rejection.
/// </summary>
public class PermissionAcceptanceHttpTests : IClassFixture<EnterpriseManagementWebApplicationFactory>
{
    private const string OrganizationRead = "OrganizationManagement.Read";
    private const string OrganizationManage = "OrganizationManagement.Manage";
    private const string PermissionManage = "PermissionManagement.Manage";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly EnterpriseManagementWebApplicationFactory _factory;

    public PermissionAcceptanceHttpTests(EnterpriseManagementWebApplicationFactory factory)
    {
        _factory = factory;
        _factory.EnsureSeedCompleteAsync().GetAwaiter().GetResult();
    }

    [Fact]
    public async Task Grant_matrix_covers_anonymous_denial_allow_revoke_and_expiry()
    {
        var tenantId = _factory.AuditTenantId.ToString();
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var userName = $"p12-user-{suffix}";
        const string password = "Limited123!";

        using var anonymous = CreateTenantClient(tenantId);
        (await anonymous.GetAsync("/api/organization/units")).StatusCode
            .Should().BeOneOf(HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden);

        var (admin, _) = await CreateAuthenticatedClientAsync("admin", "Admin123!", tenantId);
        var createUser = await admin.PostAsJsonAsync("/api/users", new
        {
            userName,
            email = $"{userName}@example.test",
            password,
            tenantId
        });
        createUser.StatusCode.Should().Be(HttpStatusCode.OK, await createUser.Content.ReadAsStringAsync());

        var (limited, _) = await CreateAuthenticatedClientAsync(userName, password, tenantId);
        var subjectId = await GetSubjectIdAsync(limited);

        (await limited.GetAsync("/api/organization/units")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await GetMyPermissionsAsync(limited)).Should().NotContain(OrganizationRead);

        var grant = await GrantAsHostAsync(admin, subjectId, OrganizationRead, tenantId);
        grant.StatusCode.Should().Be(HttpStatusCode.OK, await grant.Content.ReadAsStringAsync());

        (await limited.GetAsync("/api/organization/units")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await GetMyPermissionsAsync(limited)).Should().Contain(OrganizationRead);

        var revoke = await RevokeAsHostAsync(admin, subjectId, OrganizationRead, tenantId);
        revoke.StatusCode.Should().Be(HttpStatusCode.OK, await revoke.Content.ReadAsStringAsync());

        (await limited.GetAsync("/api/organization/units")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await GetMyPermissionsAsync(limited)).Should().NotContain(OrganizationRead);

        var pastExpiry = await GrantAsHostAsync(
            admin, subjectId, OrganizationRead, tenantId, DateTime.UtcNow.AddMinutes(-5));
        pastExpiry.StatusCode.Should().Be(
            HttpStatusCode.BadRequest,
            "an already-expired grant is refused at creation time");

        var shortLived = await GrantAsHostAsync(
            admin, subjectId, OrganizationRead, tenantId, DateTime.UtcNow.AddSeconds(2));
        shortLived.StatusCode.Should().Be(HttpStatusCode.OK, await shortLived.Content.ReadAsStringAsync());

        (await limited.GetAsync("/api/organization/units")).StatusCode.Should().Be(HttpStatusCode.OK);

        await Task.Delay(TimeSpan.FromSeconds(2.5));

        (await limited.GetAsync("/api/organization/units")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await GetMyPermissionsAsync(limited)).Should().NotContain(OrganizationRead);
        (await GetUserGrantNamesAsync(admin, subjectId)).Should()
            .NotContain(OrganizationRead, "an expired grant is not an active grant");

        var future = await GrantAsHostAsync(
            admin, subjectId, OrganizationRead, tenantId, DateTime.UtcNow.AddHours(1));
        future.StatusCode.Should().Be(HttpStatusCode.OK, await future.Content.ReadAsStringAsync());

        (await limited.GetAsync("/api/organization/units")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await GetMyPermissionsAsync(limited)).Should().Contain(OrganizationRead);
    }

    [Fact]
    public async Task Dual_tenant_matrix_isolates_data_and_rejects_cross_tenant_access()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var secondaryTenantName = $"p12-tenant-b-{suffix}";

        var (hostAdmin, _) = await CreateAuthenticatedClientAsync("admin", "Admin123!", "host");
        var createTenant = await hostAdmin.PostAsJsonAsync("/api/tenants", new
        {
            name = secondaryTenantName,
            displayName = $"P1.2 tenant B {suffix}",
            defaultConnectionString = _factory.ConnectionString
        });
        createTenant.StatusCode.Should().Be(HttpStatusCode.OK, await createTenant.Content.ReadAsStringAsync());
        var tenant = (await ReadAsync<DynamicApiResponse<TenantDto>>(createTenant))!.Data!;
        var secondaryTenantId = tenant.Id.ToString();

        // Tenant bootstrap creates a plain (non-superadmin) admin subject with the default password.
        var (secondaryAdmin, _) = await CreateAuthenticatedClientAsync("admin", "Admin123!", secondaryTenantId);
        var secondarySubjectId = await GetSubjectIdAsync(secondaryAdmin);

        (await secondaryAdmin.GetAsync("/api/organization/units")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await GetMyPermissionsAsync(secondaryAdmin)).Should().BeEmpty();

        hostAdmin.DefaultRequestHeaders.Remove("X-Tenant-Id");
        foreach (var permission in new[] { OrganizationRead, OrganizationManage, PermissionManage })
        {
            var grant = await GrantAsHostAsync(hostAdmin, secondarySubjectId, permission, secondaryTenantId);
            grant.StatusCode.Should().Be(HttpStatusCode.OK, await grant.Content.ReadAsStringAsync());
        }

        var unitId = $"p12-unit-{suffix}";
        var createUnit = await secondaryAdmin.PostAsJsonAsync(
            "/api/organization/units",
            new { id = unitId, name = "租户 B 部门", sortOrder = 1 });
        createUnit.StatusCode.Should().Be(HttpStatusCode.OK, await createUnit.Content.ReadAsStringAsync());

        var secondaryUnits = await ReadAsync<DynamicApiResponse<List<OrganizationUnitDto>>>(
            await secondaryAdmin.GetAsync("/api/organization/units"));
        secondaryUnits!.Data.Should().Contain(entry => entry.Id == unitId);

        var (primaryAdmin, _) = await CreateAuthenticatedClientAsync(
            "admin", "Admin123!", _factory.AuditTenantId.ToString());
        var primaryUnits = await ReadAsync<DynamicApiResponse<List<OrganizationUnitDto>>>(
            await primaryAdmin.GetAsync("/api/organization/units"));
        primaryUnits!.Data.Should().NotContain(entry => entry.Id == unitId,
            "tenant A must never observe tenant B rows");

        // Superadmin bypass is an explicit identity fact: the host admin may enter tenant B and
        // observe its organization tree.
        hostAdmin.DefaultRequestHeaders.Add("X-Tenant-Id", secondaryTenantId);
        var superAdminUnits = await ReadAsync<DynamicApiResponse<List<OrganizationUnitDto>>>(
            await hostAdmin.GetAsync("/api/organization/units"));
        superAdminUnits!.Data.Should().Contain(entry => entry.Id == unitId);

        // A tenant-B token may not enter tenant A's context.
        using var boundary = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost")
        });
        boundary.DefaultRequestHeaders.Add("X-Tenant-Id", _factory.AuditTenantId.ToString());
        boundary.DefaultRequestHeaders.Authorization =
            secondaryAdmin.DefaultRequestHeaders.Authorization;
        (await boundary.GetAsync("/api/organization/units")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Tenant B's admin cannot change another tenant's user, and tenant A's admin cannot write
        // a grant scoped to tenant B.
        var crossTenantSubject = await secondaryAdmin.PostAsJsonAsync(
            $"/api/permission-grants/user/{_factory.SuperAdminUserId}",
            new { permissionName = OrganizationRead, scope = "Tenant", tenantId = secondaryTenantId });
        crossTenantSubject.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var crossTenantScope = await primaryAdmin.PostAsJsonAsync(
            $"/api/permission-grants/user/{secondarySubjectId}",
            new { permissionName = OrganizationRead, scope = "Tenant", tenantId = secondaryTenantId });
        crossTenantScope.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    private HttpClient CreateTenantClient(string tenantId)
    {
        var client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost")
        });
        client.DefaultRequestHeaders.Remove("X-Tenant-Id");
        client.DefaultRequestHeaders.Add("X-Tenant-Id", tenantId);
        return client;
    }

    private async Task<(HttpClient Client, TokenResponse Login)> CreateAuthenticatedClientAsync(
        string userName,
        string password,
        string tenantId)
    {
        var client = CreateTenantClient(tenantId);
        var login = await LoginAsync(client, userName, password);
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue(
            "Bearer", login.AccessToken);
        return (client, login);
    }

    private async Task<TokenResponse> LoginAsync(HttpClient client, string userName, string password)
    {
        var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "password",
            ["username"] = userName,
            ["password"] = password,
            ["client_id"] = "test-client",
            ["scope"] = "openid profile email offline_access"
        });
        var response = await client.PostAsync("/connect/token", content);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await ReadAsync<TokenResponse>(response))!;
    }

    private static async Task<string> GetSubjectIdAsync(HttpClient client)
    {
        var response = await client.GetAsync("/connect/userinfo");
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.GetProperty("sub").GetString()!;
    }

    private static async Task<List<string>> GetMyPermissionsAsync(HttpClient client)
    {
        var response = await client.GetAsync("/api/permission-grants/me");
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var envelope = (await ReadAsync<DynamicApiResponse<UserEffectivePermissionsDto>>(response))!;
        return envelope.Data!.Permissions.ToList();
    }

    private static async Task<List<string>> GetUserGrantNamesAsync(HttpClient admin, string subjectId)
    {
        var response = await admin.GetAsync($"/api/permission-grants/user/{subjectId}");
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var envelope = (await ReadAsync<DynamicApiResponse<List<PermissionGrantDto>>>(response))!;
        return envelope.Data!.Select(grant => grant.PermissionName).ToList();
    }

    private static async Task<HttpResponseMessage> GrantAsHostAsync(
        HttpClient hostAdmin,
        string subjectId,
        string permissionName,
        string tenantId,
        DateTime? expiresAt = null)
        => await hostAdmin.PostAsJsonAsync(
            $"/api/permission-grants/user/{subjectId}",
            new { permissionName, scope = "Tenant", tenantId, expiresAt });

    private static Task<HttpResponseMessage> RevokeAsHostAsync(
        HttpClient hostAdmin,
        string subjectId,
        string permissionName,
        string tenantId)
        => hostAdmin.SendAsync(new HttpRequestMessage(
            HttpMethod.Delete,
            $"/api/permission-grants/user/{subjectId}")
        {
            Content = JsonContent.Create(new { permissionName, scope = "Tenant", tenantId })
        });

    private static async Task<T?> ReadAsync<T>(HttpResponseMessage response)
        => await response.Content.ReadFromJsonAsync<T>(JsonOptions);

    private sealed class TokenResponse
    {
        [JsonPropertyName("access_token")]
        public string AccessToken { get; set; } = string.Empty;
    }
}
