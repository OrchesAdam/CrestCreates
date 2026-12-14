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
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace CrestCreates.IntegrationTests;

/// <summary>
/// P1.4 acceptance: Customer is ACL-governed for instance writes (user allow/role allow, user deny
/// wins, removal revokes), and SalesOrder submit is governed by the credit-limit ABAC policy.
/// </summary>
public class ResourceAclAbacHttpTests : IClassFixture<EnterpriseManagementWebApplicationFactory>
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

    public ResourceAclAbacHttpTests(EnterpriseManagementWebApplicationFactory factory)
    {
        _factory = factory;
        _factory.EnsureSeedCompleteAsync().GetAwaiter().GetResult();
    }

    [Fact]
    public async Task Customer_acl_controls_instance_writes_and_user_deny_wins()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var (hostAdmin, _) = await CreateAuthenticatedClientAsync("admin", AdminPassword, HostTenantName);
        var hostTenantId = await GetTenantIdAsync(hostAdmin);

        var customer = (await GetListAsync<CustomerView>(hostAdmin, "/api/customer/all"))
            .Single(entry => entry.Code == "CUS-001");
        var customerId = customer.Id.ToString();

        var userName = $"acl-user-{suffix}";
        var created = await hostAdmin.PostAsJsonAsync("/api/users", new
        {
            userName,
            email = $"{userName}@example.test",
            password = UserPassword,
            tenantId = hostTenantId
        });
        created.StatusCode.Should().Be(HttpStatusCode.OK, await created.Content.ReadAsStringAsync());
        var userId = (await ReadAsync<DynamicApiResponse<IdentityUserDto>>(created))!.Data!.Id.ToString();

        await AssignMembershipAsync(hostAdmin, userId, "dept-sales-east", "pos-sales-rep");
        foreach (var permission in new[] { "Customer.Get", "Customer.Search", "Customer.Update" })
        {
            var grant = await hostAdmin.PostAsJsonAsync(
                $"/api/permission-grants/user/{userId}",
                new { permissionName = permission, scope = "Tenant", tenantId = hostTenantId });
            grant.StatusCode.Should().Be(HttpStatusCode.OK, await grant.Content.ReadAsStringAsync());
        }

        var (aclUser, _) = await CreateAuthenticatedClientAsync(userName, UserPassword, hostTenantId);

        (await aclUser.GetAsync($"/api/customer/{customerId}")).StatusCode.Should().Be(HttpStatusCode.OK);

        var updateBody = BuildCustomerUpdate(customer, suffix);
        (await aclUser.PutAsJsonAsync($"/api/customer/{customerId}", updateBody)).StatusCode
            .Should().Be(HttpStatusCode.Forbidden, "no ACL row allows the instance write");

        var roleName = $"acl-editors-{suffix}";
        var createRole = await hostAdmin.PostAsJsonAsync("/api/roles", new
        {
            name = roleName,
            displayName = "ACL editors",
            tenantId = hostTenantId,
            dataScope = "Self"
        });
        createRole.StatusCode.Should().Be(HttpStatusCode.OK, await createRole.Content.ReadAsStringAsync());
        var roleId = (await ReadAsync<DynamicApiResponse<IdentityRoleDto>>(createRole))!.Data!.Id.ToString();

        var assignRole = await hostAdmin.PostAsync($"/api/users/{userId}/roles/{roleId}", content: null);
        assignRole.StatusCode.Should().Be(HttpStatusCode.OK, await assignRole.Content.ReadAsStringAsync());

        var roleAllow = new
        {
            resourceType = "Customer",
            resourceId = customerId,
            permissionName = "Customer.Update",
            subjectKind = "Role",
            subjectKey = roleId,
            effect = "Allow"
        };
        await UpsertAclAsync(hostAdmin, roleAllow);

        (await aclUser.PutAsJsonAsync($"/api/customer/{customerId}", updateBody)).StatusCode
            .Should().Be(HttpStatusCode.OK, "a role allow row grants the instance write");

        var userDeny = new
        {
            resourceType = "Customer",
            resourceId = customerId,
            permissionName = "Customer.Update",
            subjectKind = "User",
            subjectKey = userId,
            effect = "Deny"
        };
        await UpsertAclAsync(hostAdmin, userDeny);

        (await aclUser.PutAsJsonAsync($"/api/customer/{customerId}", updateBody)).StatusCode
            .Should().Be(HttpStatusCode.Forbidden, "a matching user deny wins over the role allow");

        await RemoveAclAsync(hostAdmin, userDeny);

        (await aclUser.PutAsJsonAsync($"/api/customer/{customerId}", updateBody)).StatusCode
            .Should().Be(HttpStatusCode.OK, "removing the deny restores the role allow");

        await RemoveAclAsync(hostAdmin, roleAllow);

        (await aclUser.PutAsJsonAsync($"/api/customer/{customerId}", updateBody)).StatusCode
            .Should().Be(HttpStatusCode.Forbidden, "removing the allow leaves no allow path");
    }

    [Fact]
    public async Task Sales_order_submit_is_denied_when_credit_limit_is_exceeded()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var (hostAdmin, _) = await CreateAuthenticatedClientAsync("admin", AdminPassword, HostTenantName);
        var hostTenantId = await GetTenantIdAsync(hostAdmin);

        var customer = (await GetListAsync<CustomerView>(hostAdmin, "/api/customer/all"))
            .Single(entry => entry.Code == "CUS-001");
        var material = (await GetListAsync<CodeItem>(hostAdmin, "/api/material/all"))
            .Single(entry => entry.Code == "MAT-STEEL-01");
        var warehouse = (await GetListAsync<CodeItem>(hostAdmin, "/api/warehouse/all"))
            .Single(entry => entry.Code == "WH-RAW");
        var location = (await GetListAsync<LocationItem>(hostAdmin, "/api/storage-location/all"))
            .First(entry => entry.WarehouseId == warehouse.Id);

        var userName = $"abac-user-{suffix}";
        var created = await hostAdmin.PostAsJsonAsync("/api/users", new
        {
            userName,
            email = $"{userName}@example.test",
            password = UserPassword,
            tenantId = hostTenantId
        });
        created.StatusCode.Should().Be(HttpStatusCode.OK, await created.Content.ReadAsStringAsync());
        var userId = (await ReadAsync<DynamicApiResponse<IdentityUserDto>>(created))!.Data!.Id.ToString();

        foreach (var permission in new[]
                 {
                     "SalesOrder.Create", "SalesOrder.Submit", "SalesOrder.Get", "SalesOrder.Search"
                 })
        {
            var grant = await hostAdmin.PostAsJsonAsync(
                $"/api/permission-grants/user/{userId}",
                new { permissionName = permission, scope = "Tenant", tenantId = hostTenantId });
            grant.StatusCode.Should().Be(HttpStatusCode.OK, await grant.Content.ReadAsStringAsync());
        }

        var (salesUser, _) = await CreateAuthenticatedClientAsync(userName, UserPassword, hostTenantId);

        var overLimit = await CreateOrderAsync(
            salesUser, customer.Id, material.Id, warehouse.Id, location.Id, quantity: 300000m, unitPrice: 1m);
        (await salesUser.PostAsync($"/api/sales-orders/{overLimit.Id}/submit", content: null)).StatusCode
            .Should().Be(HttpStatusCode.Forbidden, "the order total exceeds the customer credit limit");

        var unchanged = await GetAsync<SalesOrderView>(salesUser, $"/api/sales-orders/{overLimit.Id}");
        unchanged.Status.Should().Be("Draft");

        var withinLimit = await CreateOrderAsync(
            salesUser, customer.Id, material.Id, warehouse.Id, location.Id, quantity: 10m, unitPrice: 10m);
        var submitted = await salesUser.PostAsync($"/api/sales-orders/{withinLimit.Id}/submit", content: null);
        submitted.StatusCode.Should().Be(HttpStatusCode.OK, await submitted.Content.ReadAsStringAsync());
        var approved = await GetAsync<SalesOrderView>(salesUser, $"/api/sales-orders/{withinLimit.Id}");
        approved.Status.Should().Be("Approved", "an in-credit order below the amount threshold is auto-approved");
    }

    private static object BuildCustomerUpdate(CustomerView customer, string suffix) => new
    {
        code = customer.Code,
        name = $"{customer.Name}-{suffix}",
        contactName = customer.ContactName,
        phone = customer.Phone,
        email = customer.Email,
        address = customer.Address,
        creditLimit = customer.CreditLimit,
        notes = customer.Notes
    };

    private static async Task<SalesOrderView> CreateOrderAsync(
        HttpClient client,
        Guid customerId,
        Guid materialId,
        Guid warehouseId,
        Guid storageLocationId,
        decimal quantity,
        decimal unitPrice)
    {
        var response = await client.PostAsJsonAsync("/api/sales-orders", new
        {
            customerId,
            notes = "P1.4 ABAC",
            lines = new[]
            {
                new
                {
                    materialId,
                    quantity,
                    unitPrice,
                    position = 1,
                    warehouseId,
                    storageLocationId
                }
            }
        });
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await ReadAsync<DynamicApiResponse<SalesOrderView>>(response))!.Data!;
    }

    private static async Task UpsertAclAsync(HttpClient admin, object body)
    {
        var response = await admin.PostAsJsonAsync("/api/resource-acls/entries", body);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    private static async Task RemoveAclAsync(HttpClient admin, object body)
    {
        var response = await admin.SendAsync(new HttpRequestMessage(
            HttpMethod.Delete, "/api/resource-acls/entries")
        {
            Content = JsonContent.Create(body)
        });
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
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

    private static async Task<List<T>> GetListAsync<T>(HttpClient client, string route)
    {
        var response = await client.GetAsync(route);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var envelope = await ReadAsync<DynamicApiResponse<List<T>>>(response);
        return envelope!.Data!;
    }

    private static async Task<T> GetAsync<T>(HttpClient client, string route)
    {
        var response = await client.GetAsync(route);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await ReadAsync<DynamicApiResponse<T>>(response))!.Data!;
    }

    private static async Task<string> GetTenantIdAsync(HttpClient client)
    {
        var response = await client.GetAsync("/connect/userinfo");
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.GetProperty("tenantid").GetString()!;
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

    private sealed class CustomerView
    {
        public Guid Id { get; set; }
        public string Code { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string? ContactName { get; set; }
        public string? Phone { get; set; }
        public string? Email { get; set; }
        public string? Address { get; set; }
        public decimal CreditLimit { get; set; }
        public string? Notes { get; set; }
    }

    private sealed class CodeItem
    {
        public Guid Id { get; set; }
        public string Code { get; set; } = string.Empty;
    }

    private sealed class LocationItem
    {
        public Guid Id { get; set; }
        public Guid WarehouseId { get; set; }
        public string Code { get; set; } = string.Empty;
    }

    private sealed class SalesOrderView
    {
        public Guid Id { get; set; }
        public string Number { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public decimal TotalAmount { get; set; }
    }
}
