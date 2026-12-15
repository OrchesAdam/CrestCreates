using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using CrestCreates.Application.Contracts.DTOs.Identity;
using CrestCreates.DynamicApi;
using EnterpriseManagement.Application.Contracts.DTOs;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace CrestCreates.IntegrationTests;

/// <summary>
/// P1.3 acceptance: Customer reads resolve the organization data scope (own organization and
/// descendants) through <c>IDataPermissionRuntime</c> in the sample, keep list and detail
/// consistent, fail closed for users without a primary organization, and let superadmin bypass.
/// </summary>
public class CustomerDataScopeHttpTests : IClassFixture<EnterpriseManagementWebApplicationFactory>
{
    private const string HostTenantName = "host";
    private const string AdminPassword = "Admin123!";
    private const string UserPassword = "ScopeUser123!";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly EnterpriseManagementWebApplicationFactory _factory;

    public CustomerDataScopeHttpTests(EnterpriseManagementWebApplicationFactory factory)
    {
        _factory = factory;
        _factory.EnsureSeedCompleteAsync().GetAwaiter().GetResult();
    }

    [Fact]
    public async Task Customer_reads_follow_organization_scope_and_fail_closed()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var (hostAdmin, _) = await CreateAuthenticatedClientAsync("admin", AdminPassword, HostTenantName);
        var hostTenantId = await GetTenantIdAsync(hostAdmin);

        var eastName = $"scope-east-{suffix}";
        var southName = $"scope-south-{suffix}";
        var directorName = $"scope-director-{suffix}";
        var outsiderName = $"scope-outsider-{suffix}";

        var userIds = new Dictionary<string, string>();
        foreach (var userName in new[] { eastName, southName, directorName, outsiderName })
        {
            var create = await hostAdmin.PostAsJsonAsync("/api/users", new
            {
                userName,
                email = $"{userName}@example.test",
                password = UserPassword,
                tenantId = hostTenantId
            });
            create.StatusCode.Should().Be(HttpStatusCode.OK, await create.Content.ReadAsStringAsync());
            var envelope = await ReadAsync<DynamicApiResponse<IdentityUserDto>>(create);
            userIds[userName] = envelope!.Data!.Id.ToString();
        }

        var (east, _) = await CreateAuthenticatedClientAsync(eastName, UserPassword, hostTenantId);
        var (south, _) = await CreateAuthenticatedClientAsync(southName, UserPassword, hostTenantId);
        var (director, _) = await CreateAuthenticatedClientAsync(directorName, UserPassword, hostTenantId);
        var (outsider, _) = await CreateAuthenticatedClientAsync(outsiderName, UserPassword, hostTenantId);

        await AssignMembershipAsync(hostAdmin, userIds[eastName], "dept-sales-east", "pos-sales-rep");
        await AssignMembershipAsync(hostAdmin, userIds[southName], "dept-sales-south", "pos-sales-rep");
        await AssignMembershipAsync(hostAdmin, userIds[directorName], "dept-sales", "pos-sales-director");

        foreach (var client in new[] { east, south, director, outsider })
        {
            var subjectId = await GetSubjectIdAsync(client);
            foreach (var permission in new[] { "Customer.Get", "Customer.Search" })
            {
                var grant = await hostAdmin.PostAsJsonAsync(
                    $"/api/permission-grants/user/{subjectId}",
                    new { permissionName = permission, scope = "Tenant", tenantId = hostTenantId });
                grant.StatusCode.Should().Be(HttpStatusCode.OK, await grant.Content.ReadAsStringAsync());
            }
        }

        var allCustomers = await GetCustomersAsync(hostAdmin);
        var eastCustomer = allCustomers.Single(customer => customer.Code == "CUS-001");
        var southCustomer = allCustomers.Single(customer => customer.Code == "CUS-002");

        var eastVisible = await GetCustomersAsync(east);
        eastVisible.Select(customer => customer.Code).Should().BeEquivalentTo(new[] { "CUS-001" });

        var southVisible = await GetCustomersAsync(south);
        southVisible.Select(customer => customer.Code).Should().BeEquivalentTo(new[] { "CUS-002" });

        var directorVisible = await GetCustomersAsync(director);
        directorVisible.Select(customer => customer.Code).Should()
            .BeEquivalentTo(new[] { "CUS-001", "CUS-002" },
                "the sales department scope includes its descendant regions");

        (await outsider.GetAsync("/api/customer/all")).StatusCode.Should()
            .Be(HttpStatusCode.Forbidden, "a user without a primary organization resolves to the None scope");

        (await east.GetAsync($"/api/customer/{eastCustomer.Id}")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await east.GetAsync($"/api/customer/{southCustomer.Id}")).StatusCode.Should()
            .Be(HttpStatusCode.NotFound, "the detail endpoint applies the same scope as the list");

        var adminVisible = await GetCustomersAsync(hostAdmin);
        adminVisible.Select(customer => customer.Code).Should()
            .Contain(new[] { "CUS-001", "CUS-002" }, "superadmin bypasses the organization scope");
    }

    private async Task AssignMembershipAsync(
        HttpClient admin,
        string userId,
        string organizationUnitId,
        string positionId)
    {
        var response = await admin.PostAsJsonAsync("/api/organization/memberships", new
        {
            userId,
            organizationUnitId,
            positionId,
            isPrimary = true
        });
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    private static async Task<string> GetTenantIdAsync(HttpClient client)
    {
        var response = await client.GetAsync("/connect/userinfo");
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.GetProperty("tenantid").GetString()!;
    }

    private static async Task<string> GetSubjectIdAsync(HttpClient client)
    {
        var response = await client.GetAsync("/connect/userinfo");
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.GetProperty("sub").GetString()!;
    }

    private static async Task<List<CustomerDto>> GetCustomersAsync(HttpClient client)
    {
        var response = await client.GetAsync("/api/customer/all");
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var envelope = await ReadAsync<DynamicApiResponse<List<CustomerDto>>>(response);
        return envelope!.Data!;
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
        client.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", login.AccessToken);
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
