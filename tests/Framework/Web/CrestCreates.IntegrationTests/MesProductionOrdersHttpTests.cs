using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using CrestCreates.Application.Contracts.DTOs.Tenants;
using CrestCreates.DynamicApi;
using EnterpriseManagement.Application.Contracts.DTOs;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace CrestCreates.IntegrationTests;

/// <summary>
/// P1.6 acceptance: the first PalORM module (MES) is wired end to end in the sample host —
/// versioned DDL applied on startup, generated mapping validated against it, demo rows seeded
/// for the primary tenant, HTTP CRUD guarded by the module's permission catalog, and tenant
/// row filtering enforced by the bounded repository.
/// </summary>
public class MesProductionOrdersHttpTests : IClassFixture<EnterpriseManagementWebApplicationFactory>
{
    private const string HostTenantName = "host";
    private const string AdminPassword = "Admin123!";
    private const string TenantBAdminName = "tenant-b-admin";
    private const string TenantBAdminPassword = "TenantBAdmin#2026";
    private const string UserPassword = "MesUser123!";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly EnterpriseManagementWebApplicationFactory _factory;

    public MesProductionOrdersHttpTests(EnterpriseManagementWebApplicationFactory factory)
    {
        _factory = factory;
        _factory.EnsureSeedCompleteAsync().GetAwaiter().GetResult();
    }

    [Fact]
    public async Task Seeded_orders_are_listed_and_crud_runs_with_permission_guards()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var (admin, _) = await CreateAuthenticatedClientAsync("admin", AdminPassword, HostTenantName);
        var hostTenantId = await GetTenantIdAsync(admin);

        var seeded = await GetAllAsync(admin);
        seeded.Select(order => order.OrderNumber).Should().Contain(new[] { "MES-PO-0001", "MES-PO-0002" });

        var userName = $"mes-user-{suffix}";
        var createUser = await admin.PostAsJsonAsync("/api/users", new
        {
            userName,
            email = $"{userName}@example.test",
            password = UserPassword,
            tenantId = hostTenantId
        });
        createUser.StatusCode.Should().Be(HttpStatusCode.OK, await createUser.Content.ReadAsStringAsync());

        var (userClient, _) = await CreateAuthenticatedClientAsync(userName, UserPassword, hostTenantId);
        (await userClient.GetAsync("/api/mes-production-orders/all")).StatusCode.Should()
            .Be(HttpStatusCode.Forbidden, "the MES permission catalog is enforced before the repository is entered");

        var subjectId = await GetSubjectIdAsync(userClient);
        foreach (var permission in new[]
                 {
                     "MesProductionOrder.Create",
                     "MesProductionOrder.Get",
                     "MesProductionOrder.Search",
                     "MesProductionOrder.Update",
                     "MesProductionOrder.Delete"
                 })
        {
            var grant = await admin.PostAsJsonAsync(
                $"/api/permission-grants/user/{subjectId}",
                new { permissionName = permission, scope = "Tenant", tenantId = hostTenantId });
            grant.StatusCode.Should().Be(HttpStatusCode.OK, await grant.Content.ReadAsStringAsync());
        }

        (await GetAllAsync(userClient)).Select(order => order.OrderNumber).Should()
            .Contain(new[] { "MES-PO-0001", "MES-PO-0002" });

        var orderNumber = $"MES-PO-T-{suffix}";
        var create = await userClient.PostAsJsonAsync("/api/mes-production-orders", new
        {
            orderNumber,
            materialCode = "MAT-001",
            quantity = 10,
            plannedStartDate = DateTime.UtcNow.AddDays(3)
        });
        create.StatusCode.Should().Be(HttpStatusCode.OK, await create.Content.ReadAsStringAsync());
        var created = (await ReadAsync<DynamicApiResponse<MesProductionOrderDto>>(create))!.Data!;
        created.OrderNumber.Should().Be(orderNumber);
        created.Status.Should().Be(EnterpriseManagement.Domain.Shared.Enums.MesProductionOrderStatus.Draft);
        created.TenantId.Should().Be(hostTenantId);
        created.CreatorId.Should().Be(Guid.Parse(subjectId));

        var detail = await ReadAsync<DynamicApiResponse<MesProductionOrderDto>>(
            await userClient.GetAsync($"/api/mes-production-orders/{created.Id}"));
        detail!.Data!.Quantity.Should().Be(10);

        var update = await userClient.PutAsJsonAsync($"/api/mes-production-orders/{created.Id}", new
        {
            id = created.Id,
            orderNumber,
            materialCode = "MAT-009",
            quantity = 25,
            status = created.Status,
            plannedStartDate = DateTime.UtcNow.AddDays(5),
            concurrencyStamp = created.ConcurrencyStamp
        });
        update.StatusCode.Should().Be(HttpStatusCode.OK, await update.Content.ReadAsStringAsync());
        var updated = (await ReadAsync<DynamicApiResponse<MesProductionOrderDto>>(update))!.Data!;
        updated.Quantity.Should().Be(25);
        updated.MaterialCode.Should().Be("MAT-009");
        updated.ConcurrencyStamp.Should().NotBe(created.ConcurrencyStamp, "the repository rotates the stamp on update");

        var delete = new HttpRequestMessage(HttpMethod.Delete, $"/api/mes-production-orders/{created.Id}");
        delete.Headers.Add("If-Match", $"\"{updated.ConcurrencyStamp}\"");
        (await userClient.SendAsync(delete)).StatusCode.Should().Be(HttpStatusCode.OK);

        (await userClient.GetAsync($"/api/mes-production-orders/{created.Id}")).StatusCode.Should()
            .Be(HttpStatusCode.NotFound, "the deleted order is fail-closed invisible");
    }

    [Fact]
    public async Task Tenant_isolation_filters_mes_orders_per_tenant()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var (admin, _) = await CreateAuthenticatedClientAsync("admin", AdminPassword, HostTenantName);
        var hostTenantId = await GetTenantIdAsync(admin);

        var tenants = await ReadAsync<DynamicApiResponse<List<TenantDto>>>(
            await admin.GetAsync("/api/tenants"));
        var tenantB = tenants!.Data!.Single(tenant => tenant.Name == "tenant-b");
        var tenantBId = tenantB.Id.ToString();

        var (tenantBAdmin, _) = await CreateAuthenticatedClientAsync(
            TenantBAdminName, TenantBAdminPassword, tenantBId);
        var tenantBSubjectId = await GetSubjectIdAsync(tenantBAdmin);

        // Host superadmin grants tenant-scoped MES rights to the tenant-B admin.
        admin.DefaultRequestHeaders.Remove("X-Tenant-Id");
        foreach (var permission in new[]
                 {
                     "MesProductionOrder.Create",
                     "MesProductionOrder.Get",
                     "MesProductionOrder.Search"
                 })
        {
            var grant = await admin.PostAsJsonAsync(
                $"/api/permission-grants/user/{tenantBSubjectId}",
                new { permissionName = permission, scope = "Tenant", tenantId = tenantBId });
            grant.StatusCode.Should().Be(HttpStatusCode.OK, await grant.Content.ReadAsStringAsync());
        }

        (await GetAllAsync(tenantBAdmin)).Should().BeEmpty("tenant B has no MES seed rows of its own");

        var orderNumber = $"MES-PO-B-{suffix}";
        var create = await tenantBAdmin.PostAsJsonAsync("/api/mes-production-orders", new
        {
            orderNumber,
            materialCode = "MAT-002",
            quantity = 5,
            plannedStartDate = DateTime.UtcNow.AddDays(6)
        });
        create.StatusCode.Should().Be(HttpStatusCode.OK, await create.Content.ReadAsStringAsync());

        var tenantBOrders = await GetAllAsync(tenantBAdmin);
        tenantBOrders.Select(order => order.OrderNumber).Should().Contain(orderNumber);
        tenantBOrders.Should().NotContain(order => order.OrderNumber.StartsWith("MES-PO-000", StringComparison.Ordinal),
            "host seed rows carry the host tenant id");

        admin.DefaultRequestHeaders.Remove("X-Tenant-Id");
        admin.DefaultRequestHeaders.Add("X-Tenant-Id", hostTenantId);
        var hostOrders = await GetAllAsync(admin);
        hostOrders.Select(order => order.OrderNumber).Should().Contain(new[] { "MES-PO-0001", "MES-PO-0002" });
        hostOrders.Select(order => order.OrderNumber).Should().NotContain(orderNumber,
            "PalORM read filters keep tenant B rows out of the host tenant view");
        hostOrders.Where(order => order.OrderNumber.StartsWith("MES-PO-000", StringComparison.Ordinal))
            .Select(order => order.TenantId).Should().OnlyContain(tenantId => tenantId == hostTenantId);
    }

    private async Task<List<MesProductionOrderDto>> GetAllAsync(HttpClient client)
    {
        var response = await client.GetAsync("/api/mes-production-orders/all");
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var envelope = await ReadAsync<DynamicApiResponse<List<MesProductionOrderDto>>>(response);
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

    private static async Task<T?> ReadAsync<T>(HttpResponseMessage response)
        => await response.Content.ReadFromJsonAsync<T>(JsonOptions);

    private sealed class TokenResponse
    {
        [JsonPropertyName("access_token")]
        public string AccessToken { get; set; } = string.Empty;
    }
}
