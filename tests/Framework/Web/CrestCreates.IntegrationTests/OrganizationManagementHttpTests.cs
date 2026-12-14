using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using CrestCreates.Application.Contracts.DTOs.Organization;
using CrestCreates.DynamicApi;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace CrestCreates.IntegrationTests;

public class OrganizationManagementHttpTests : IClassFixture<EnterpriseManagementWebApplicationFactory>
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly EnterpriseManagementWebApplicationFactory _factory;

    public OrganizationManagementHttpTests(EnterpriseManagementWebApplicationFactory factory)
    {
        _factory = factory;
        _factory.EnsureSeedCompleteAsync().GetAwaiter().GetResult();
    }

    [Fact]
    public async Task Organization_management_round_trip_denies_without_permission_and_rejects_cycles()
    {
        var tenantId = _factory.AuditTenantId.ToString();
        var suffix = Guid.NewGuid().ToString("N")[..8];

        using var anonymous = _factory.CreateClient();
        anonymous.DefaultRequestHeaders.Add("X-Tenant-Id", tenantId);
        (await anonymous.GetAsync("/api/organization/units")).StatusCode
            .Should().BeOneOf(HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden);

        var (admin, _) = await CreateAuthenticatedClientAsync("admin", "Admin123!", tenantId);

        var deptId = $"it-dept-{suffix}";
        var childId = $"it-child-{suffix}";
        var positionId = $"it-pos-{suffix}";

        var createUnit = await admin.PostAsJsonAsync(
            "/api/organization/units",
            new { id = deptId, name = "IT 部门", code = "IT", sortOrder = 1 });
        createUnit.StatusCode.Should().Be(HttpStatusCode.OK, await createUnit.Content.ReadAsStringAsync());
        var unit = (await ReadAsync<DynamicApiResponse<OrganizationUnitDto>>(createUnit))!.Data!;
        unit.Id.Should().Be(deptId);

        var createChild = await admin.PostAsJsonAsync(
            "/api/organization/units",
            new { id = childId, parentId = deptId, name = "IT 子部门", sortOrder = 2 });
        createChild.StatusCode.Should().Be(HttpStatusCode.OK, await createChild.Content.ReadAsStringAsync());

        var createPosition = await admin.PostAsJsonAsync(
            "/api/organization/positions",
            new { id = positionId, name = "IT 经理", code = "ITM" });
        createPosition.StatusCode.Should().Be(HttpStatusCode.OK, await createPosition.Content.ReadAsStringAsync());

        var assign = await admin.PostAsJsonAsync(
            "/api/organization/memberships",
            new
            {
                userId = _factory.SuperAdminUserId,
                organizationUnitId = deptId,
                positionId,
                isPrimary = true
            });
        assign.StatusCode.Should().Be(HttpStatusCode.OK, await assign.Content.ReadAsStringAsync());
        var membership = (await ReadAsync<DynamicApiResponse<OrganizationMembershipDto>>(assign))!.Data!;
        membership.OrganizationUnitId.Should().Be(deptId);
        membership.IsPrimary.Should().BeTrue();

        var units = await admin.GetAsync("/api/organization/units");
        units.StatusCode.Should().Be(HttpStatusCode.OK);
        var unitList = (await ReadAsync<DynamicApiResponse<List<OrganizationUnitDto>>>(units))!.Data!;
        unitList.Should().Contain(entry => entry.Id == deptId && entry.ParentId == null);
        unitList.Should().Contain(entry => entry.Id == childId && entry.ParentId == deptId);

        var context = await admin.GetAsync($"/api/organization/users/{_factory.SuperAdminUserId}/context");
        context.StatusCode.Should().Be(HttpStatusCode.OK);
        var userContext = (await ReadAsync<DynamicApiResponse<OrganizationUserContextDto>>(context))!.Data!;
        userContext.OrganizationUnitIds.Should().Contain(deptId);
        userContext.PositionIds.Should().Contain(positionId);

        var secondDeptId = $"it-dept2-{suffix}";
        var createSecondUnit = await admin.PostAsJsonAsync(
            "/api/organization/units",
            new { id = secondDeptId, name = "IT 第二部门", sortOrder = 3 });
        createSecondUnit.StatusCode.Should().Be(HttpStatusCode.OK, await createSecondUnit.Content.ReadAsStringAsync());

        var assignSecond = await admin.PostAsJsonAsync(
            "/api/organization/memberships",
            new
            {
                userId = _factory.SuperAdminUserId,
                organizationUnitId = secondDeptId,
                positionId,
                isPrimary = true
            });
        assignSecond.StatusCode.Should().Be(HttpStatusCode.OK, await assignSecond.Content.ReadAsStringAsync());

        var membershipsByUser = await admin.GetAsync(
            $"/api/organization/memberships?userId={_factory.SuperAdminUserId}");
        membershipsByUser.StatusCode.Should().Be(HttpStatusCode.OK);
        var membershipList = (await ReadAsync<DynamicApiResponse<List<OrganizationMembershipDto>>>(membershipsByUser))!.Data!;
        membershipList.Should().Contain(entry => entry.OrganizationUnitId == deptId && !entry.IsPrimary);
        membershipList.Should().Contain(entry => entry.OrganizationUnitId == secondDeptId && entry.IsPrimary);

        var cycle = await admin.PutAsJsonAsync(
            $"/api/organization/units/{deptId}",
            new { parentId = childId, name = "IT 部门", sortOrder = 1 });
        cycle.StatusCode.Should().Be(HttpStatusCode.BadRequest, await cycle.Content.ReadAsStringAsync());

        var limitedUserName = $"org-limited-{suffix}";
        const string limitedPassword = "Limited123!";
        var createUser = await admin.PostAsJsonAsync(
            "/api/users",
            new
            {
                userName = limitedUserName,
                email = $"{limitedUserName}@example.test",
                password = limitedPassword,
                tenantId
            });
        createUser.StatusCode.Should().Be(HttpStatusCode.OK, await createUser.Content.ReadAsStringAsync());

        var (limited, _) = await CreateAuthenticatedClientAsync(limitedUserName, limitedPassword, tenantId);
        (await limited.GetAsync("/api/organization/units")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await limited.PostAsJsonAsync("/api/organization/units", new { name = "无权限部门" }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var remove = await admin.DeleteAsync(
            $"/api/organization/memberships/{membership.Id}?userId={_factory.SuperAdminUserId}");
        remove.StatusCode.Should().Be(HttpStatusCode.OK, await remove.Content.ReadAsStringAsync());

        var contextAfter = await admin.GetAsync($"/api/organization/users/{_factory.SuperAdminUserId}/context");
        contextAfter.StatusCode.Should().Be(HttpStatusCode.OK);
        var userContextAfter = (await ReadAsync<DynamicApiResponse<OrganizationUserContextDto>>(contextAfter))!.Data!;
        userContextAfter.OrganizationUnitIds.Should().NotContain(deptId);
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

    private static async Task<T?> ReadAsync<T>(HttpResponseMessage response)
        => await response.Content.ReadFromJsonAsync<T>(JsonOptions);

    private sealed class TokenResponse
    {
        [JsonPropertyName("access_token")]
        public string AccessToken { get; set; } = string.Empty;
    }
}
