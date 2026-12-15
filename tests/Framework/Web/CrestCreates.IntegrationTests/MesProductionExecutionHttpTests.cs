using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using CrestCreates.DynamicApi;
using EnterpriseManagement.Application.Contracts.DTOs;
using EnterpriseManagement.Domain.Shared.Enums;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace CrestCreates.IntegrationTests;

/// <summary>
/// P2.1 acceptance: the MES production-execution closure runs on the PalORM scaffold —
/// order release → work orders → start → operation reports → work-order complete →
/// production-order complete, with fail-closed transition rules and permission guards.
/// </summary>
public class MesProductionExecutionHttpTests : IClassFixture<EnterpriseManagementWebApplicationFactory>
{
    private const string HostTenantName = "host";
    private const string AdminPassword = "Admin123!";
    private const string UserPassword = "MesExec123!";

    private static readonly string[] ExecutionPermissions =
    [
        "MesProductionOrder.Create",
        "MesProductionOrder.Get",
        "MesProductionOrder.Search",
        "MesProductionOrder.Release",
        "MesProductionOrder.Start",
        "MesProductionOrder.Complete",
        "MesWorkOrder.Create",
        "MesWorkOrder.Get",
        "MesWorkOrder.Search",
        "MesWorkOrder.Start",
        "MesWorkOrder.Report",
        "MesWorkOrder.Complete"
    ];

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly EnterpriseManagementWebApplicationFactory _factory;

    public MesProductionExecutionHttpTests(EnterpriseManagementWebApplicationFactory factory)
    {
        _factory = factory;
        _factory.EnsureSeedCompleteAsync().GetAwaiter().GetResult();
    }

    [Fact]
    public async Task Production_execution_closure_reports_quantities_and_enforces_transitions()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var (admin, _) = await CreateAuthenticatedClientAsync("admin", AdminPassword, HostTenantName);
        var hostTenantId = await GetTenantIdAsync(admin);

        var userName = $"mes-exec-{suffix}";
        var createUser = await admin.PostAsJsonAsync("/api/users", new
        {
            userName,
            email = $"{userName}@example.test",
            password = UserPassword,
            tenantId = hostTenantId
        });
        createUser.StatusCode.Should().Be(HttpStatusCode.OK, await createUser.Content.ReadAsStringAsync());

        var (client, _) = await CreateAuthenticatedClientAsync(userName, UserPassword, hostTenantId);
        var subjectId = await GetSubjectIdAsync(client);
        foreach (var permission in ExecutionPermissions)
        {
            var grant = await admin.PostAsJsonAsync(
                $"/api/permission-grants/user/{subjectId}",
                new { permissionName = permission, scope = "Tenant", tenantId = hostTenantId });
            grant.StatusCode.Should().Be(HttpStatusCode.OK, await grant.Content.ReadAsStringAsync());
        }

        var orderNumber = $"MES-PO-X-{suffix}";
        var created = await CreateOrderAsync(client, orderNumber, quantity: 30);
        created.Status.Should().Be(MesProductionOrderStatus.Draft);

        (await PostAsync(client, $"/api/mes-production-orders/{created.Id}/start")).StatusCode.Should()
            .Be(HttpStatusCode.BadRequest, "a draft order cannot start before release");

        var released = await PostOrderAsync(client, $"/api/mes-production-orders/{created.Id}/release");
        released.Status.Should().Be(MesProductionOrderStatus.Released);

        var workOrder = await CreateWorkOrderAsync(client, created.Id, "OP-10", "下料", plannedQuantity: 20);
        workOrder.Status.Should().Be(MesWorkOrderStatus.Planned);

        var duplicate = await client.PostAsJsonAsync("/api/mes-work-orders", new
        {
            productionOrderId = created.Id,
            operationCode = "OP-10",
            operationName = "下料-重复",
            plannedQuantity = 5
        });
        duplicate.StatusCode.Should().Be(HttpStatusCode.BadRequest, "operation codes are unique per production order");

        var startedOrder = await PostOrderAsync(client, $"/api/mes-production-orders/{created.Id}/start");
        startedOrder.Status.Should().Be(MesProductionOrderStatus.InProduction);

        var startedWorkOrder = await PostWorkOrderAsync(client, $"/api/mes-work-orders/{workOrder.Id}/start");
        startedWorkOrder.Status.Should().Be(MesWorkOrderStatus.InProgress);

        var firstReport = await PostWorkOrderAsync(client, $"/api/mes-work-orders/{workOrder.Id}/reports", new
        {
            quantity = 12,
            qualifiedQuantity = 11,
            note = "首班"
        });
        firstReport.CompletedQuantity.Should().Be(12);
        firstReport.QualifiedQuantity.Should().Be(11);

        (await PostAsync(client, $"/api/mes-work-orders/{workOrder.Id}/complete")).StatusCode.Should()
            .Be(HttpStatusCode.BadRequest, "an unfinished quantity cannot complete");

        var secondReport = await PostWorkOrderAsync(client, $"/api/mes-work-orders/{workOrder.Id}/reports", new
        {
            quantity = 8,
            qualifiedQuantity = 8,
            note = "次班"
        });
        secondReport.CompletedQuantity.Should().Be(20);
        secondReport.QualifiedQuantity.Should().Be(19);

        var completedWorkOrder = await PostWorkOrderAsync(client, $"/api/mes-work-orders/{workOrder.Id}/complete");
        completedWorkOrder.Status.Should().Be(MesWorkOrderStatus.Completed);

        (await PostAsync(client, $"/api/mes-work-orders/{workOrder.Id}/reports", new
        {
            quantity = 1,
            qualifiedQuantity = 1
        })).StatusCode.Should().Be(HttpStatusCode.BadRequest, "completed work orders reject further reports");

        var secondWorkOrder = await CreateWorkOrderAsync(client, created.Id, "OP-20", "装配", plannedQuantity: 10);
        await PostWorkOrderAsync(client, $"/api/mes-work-orders/{secondWorkOrder.Id}/start");
        await PostWorkOrderAsync(client, $"/api/mes-work-orders/{secondWorkOrder.Id}/reports", new
        {
            quantity = 10,
            qualifiedQuantity = 10
        });

        (await PostAsync(client, $"/api/mes-production-orders/{created.Id}/complete")).StatusCode.Should()
            .Be(HttpStatusCode.BadRequest, "unfinished work orders keep the production order open");

        var completedSecond = await PostWorkOrderAsync(client, $"/api/mes-work-orders/{secondWorkOrder.Id}/complete");
        completedSecond.Status.Should().Be(MesWorkOrderStatus.Completed);

        var completedOrder = await PostOrderAsync(client, $"/api/mes-production-orders/{created.Id}/complete");
        completedOrder.Status.Should().Be(MesProductionOrderStatus.Completed);

        var workOrders = await GetAsync<DynamicApiResponse<List<MesWorkOrderDto>>>(
            client, $"/api/mes-work-orders?productionOrderId={created.Id}");
        workOrders!.Data!.Select(order => order.OperationCode).Should().Equal("OP-10", "OP-20");

        var reports = await GetAsync<DynamicApiResponse<List<MesOperationReportDto>>>(
            client, $"/api/mes-work-orders/{workOrder.Id}/reports");
        reports!.Data!.Should().HaveCount(2);
        reports.Data!.Sum(report => report.Quantity).Should().Be(20);
        reports.Data!.Sum(report => report.QualifiedQuantity).Should().Be(19);
        reports.Data!.Should().OnlyContain(report => report.ReportedByUserId == Guid.Parse(subjectId));

        (await client.GetAsync($"/api/mes-work-orders/{Guid.NewGuid()}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    private async Task<MesProductionOrderDto> CreateOrderAsync(HttpClient client, string orderNumber, int quantity)
    {
        var response = await client.PostAsJsonAsync("/api/mes-production-orders", new
        {
            orderNumber,
            materialCode = "MAT-001",
            quantity,
            plannedStartDate = DateTime.UtcNow.AddDays(2)
        });
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await ReadAsync<DynamicApiResponse<MesProductionOrderDto>>(response))!.Data!;
    }

    private async Task<MesProductionOrderDto> PostOrderAsync(HttpClient client, string route)
        => await PostAsync<MesProductionOrderDto>(client, route);

    private async Task<MesWorkOrderDto> CreateWorkOrderAsync(
        HttpClient client, Guid productionOrderId, string operationCode, string operationName, int plannedQuantity)
    {
        var response = await client.PostAsJsonAsync("/api/mes-work-orders", new
        {
            productionOrderId,
            operationCode,
            operationName,
            plannedQuantity
        });
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await ReadAsync<DynamicApiResponse<MesWorkOrderDto>>(response))!.Data!;
    }

    private async Task<MesWorkOrderDto> PostWorkOrderAsync(HttpClient client, string route, object? body = null)
    {
        var response = body is null
            ? await client.PostAsync(route, null)
            : await client.PostAsJsonAsync(route, body);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await ReadAsync<DynamicApiResponse<MesWorkOrderDto>>(response))!.Data!;
    }

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string route)
        => await client.PostAsync(route, null);

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string route, object body)
        => await client.PostAsJsonAsync(route, body);

    private static async Task<T> PostAsync<T>(HttpClient client, string route)
    {
        var response = await client.PostAsync(route, null);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await ReadAsync<DynamicApiResponse<T>>(response))!.Data!;
    }

    private static async Task<T?> GetAsync<T>(HttpClient client, string route)
    {
        var response = await client.GetAsync(route);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await ReadAsync<T>(response);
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
        string userName, string password, string tenantId)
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
