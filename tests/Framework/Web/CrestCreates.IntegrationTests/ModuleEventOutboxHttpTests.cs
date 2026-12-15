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
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Npgsql;
using Xunit;

namespace CrestCreates.IntegrationTests;

/// <summary>
/// P2.4 acceptance: PalORM module integration events are appended inside the same native
/// transaction as the business write (lease + IPalOrmTransactionBorrower) and delivered through
/// the durable outbox to the RabbitMQ integration transport.
/// </summary>
public class ModuleEventOutboxHttpTests : IClassFixture<EnterpriseManagementWebApplicationFactory>
{
    private const string HostTenantName = "host";
    private const string AdminPassword = "Admin123!";
    private const string UserPassword = "ModuleEvt123!";

    private static readonly string[] MesPermissions =
    [
        "MesProductionOrder.Create",
        "MesProductionOrder.Get",
        "MesProductionOrder.Search",
        "MesProductionOrder.Release",
        "MesProductionOrder.Start",
        "MesWorkOrder.Create",
        "MesWorkOrder.Get",
        "MesWorkOrder.Search",
        "MesWorkOrder.Start",
        "MesWorkOrder.Report",
        "MesWorkOrder.Complete"
    ];

    private static readonly string[] CrmPermissions =
    [
        "CrmLead.Create",
        "CrmLead.Get",
        "CrmLead.Search",
        "CrmLead.Qualify",
        "CrmLead.Convert",
        "CrmOpportunity.Get",
        "CrmQuote.Create",
        "CrmQuote.Get",
        "CrmQuote.Submit",
        "CrmQuote.Accept",
        "CrmContract.Create",
        "CrmContract.Get",
        "CrmContract.Activate"
    ];

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly EnterpriseManagementWebApplicationFactory _factory;

    public ModuleEventOutboxHttpTests(EnterpriseManagementWebApplicationFactory factory)
    {
        _factory = factory;
        _factory.EnsureSeedCompleteAsync().GetAwaiter().GetResult();
    }

    [Fact]
    public async Task Work_order_completion_appends_and_delivers_integration_event()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var (admin, _) = await CreateAuthenticatedClientAsync("admin", AdminPassword, HostTenantName);
        var hostTenantId = await GetTenantIdAsync(admin);
        await EnableFeatureAsync(admin, hostTenantId, "Erp.MesIntegration");

        var (client, _) = await CreateAuthorizedClientAsync(admin, $"evt-mes-{suffix}", hostTenantId, MesPermissions);

        var order = await PostAsync<MesProductionOrderDto>(client, "/api/mes-production-orders", new
        {
            orderNumber = $"MES-PO-EVT-{suffix}",
            materialCode = "MAT-001",
            quantity = 10,
            plannedStartDate = DateTime.UtcNow.AddDays(2)
        });
        await PostAsync<MesProductionOrderDto>(client, $"/api/mes-production-orders/{order.Id}/release");
        var workOrder = await PostAsync<MesWorkOrderDto>(client, "/api/mes-work-orders", new
        {
            productionOrderId = order.Id,
            operationCode = "OP-10",
            operationName = "下料",
            plannedQuantity = 10
        });
        await PostAsync<MesWorkOrderDto>(client, $"/api/mes-work-orders/{workOrder.Id}/start");
        await PostAsync<MesWorkOrderDto>(client, $"/api/mes-work-orders/{workOrder.Id}/reports", new
        {
            quantity = 10,
            qualifiedQuantity = 9
        });
        await PostAsync<MesWorkOrderDto>(client, $"/api/mes-work-orders/{workOrder.Id}/complete");

        var messageId = $"erp.mes.work-order-completed:{workOrder.Id:D}";
        var row = await WaitForOutboxRowAsync(messageId, TimeSpan.FromSeconds(30));
        row.ContractId.Should().Be("crest.erp.mes.work-order-completed/v1");
        row.EventName.Should().Be("erp.mes.work-order-completed");
        row.Payload.Should().Contain(workOrder.Id.ToString());

        await WaitForOutboxStatusAsync(messageId, status: 2, TimeSpan.FromSeconds(60));
    }

    [Fact]
    public async Task Contract_activation_appends_and_delivers_integration_event()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var (admin, _) = await CreateAuthenticatedClientAsync("admin", AdminPassword, HostTenantName);
        var hostTenantId = await GetTenantIdAsync(admin);
        await EnableFeatureAsync(admin, hostTenantId, "Erp.CrmIntegration");

        var (client, _) = await CreateAuthorizedClientAsync(admin, $"evt-crm-{suffix}", hostTenantId, CrmPermissions);
        var customers = await GetAsync<DynamicApiResponse<List<CustomerDto>>>(admin, "/api/customer/all");
        var customer = customers!.Data!.Single(entry => entry.Code == "CUS-001");

        var leadCode = $"CRM-EVT-{suffix}";
        var lead = await PostAsync<CrmLeadDto>(client, "/api/crm-pipeline/leads", new
        {
            code = leadCode,
            name = "P2.4 事件线索",
            source = "官网",
            contactName = "钱工"
        });
        await PostAsync<CrmLeadDto>(client, $"/api/crm-pipeline/leads/{lead.Id}/qualify");
        var opportunity = await PostAsync<CrmOpportunityDto>(
            client, $"/api/crm-pipeline/leads/{lead.Id}/convert",
            new { customerId = customer.Id, estimatedAmount = 15000m });
        var quote = await PostAsync<CrmQuoteDto>(client, "/api/crm-sales/quotes", new
        {
            quoteNumber = $"QT-EVT-{suffix}",
            opportunityId = opportunity.Id,
            amount = 15000m,
            validUntil = DateTime.UtcNow.AddDays(7)
        });
        await PostAsync<CrmQuoteDto>(client, $"/api/crm-sales/quotes/{quote.Id}/submit");
        await PostAsync<CrmQuoteDto>(client, $"/api/crm-sales/quotes/{quote.Id}/accept");
        var contract = await PostAsync<CrmContractDto>(client, "/api/crm-sales/contracts", new
        {
            contractNumber = $"CT-EVT-{suffix}",
            quoteId = quote.Id
        });
        await PostAsync<CrmContractDto>(client, $"/api/crm-sales/contracts/{contract.Id}/activate");

        var messageId = $"erp.crm.contract-activated:{contract.Id:D}";
        var row = await WaitForOutboxRowAsync(messageId, TimeSpan.FromSeconds(30));
        row.ContractId.Should().Be("crest.erp.crm.contract-activated/v1");
        row.EventName.Should().Be("erp.crm.contract-activated");
        row.Payload.Should().Contain(contract.Id.ToString());
        row.Payload.Should().Contain(opportunity.Id.ToString());

        await WaitForOutboxStatusAsync(messageId, status: 2, TimeSpan.FromSeconds(60));
    }

    private async Task<(string ContractId, string EventName, string Payload, int Status)> WaitForOutboxRowAsync(
        string messageId, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            var row = await ReadOutboxRowAsync(messageId);
            if (row is not null)
            {
                return row.Value;
            }
            await Task.Delay(500);
        }
        throw new TimeoutException($"Outbox message '{messageId}' was not persisted within {timeout}.");
    }

    private async Task<bool> WaitForOutboxStatusAsync(string messageId, int status, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        string lastState = "missing";
        while (DateTime.UtcNow < deadline)
        {
            var state = await ReadOutboxStateAsync(messageId);
            lastState = state ?? "missing";
            if (state is not null && state.StartsWith($"status={status};", StringComparison.Ordinal))
            {
                return true;
            }
            await Task.Delay(500);
        }
        throw new TimeoutException($"Outbox message '{messageId}' did not reach status {status}: {lastState}");
    }

    private async Task<string?> ReadOutboxStateAsync(string messageId)
    {
        await using var connection = new NpgsqlConnection(_factory.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            select status, attempt_count, coalesce(last_failure_code, '-'), coalesce(terminal_failure_code, '-'),
                   contract_id, event_name, required_consumer_ids_json::text, convert_from(payload_utf8, 'UTF8')
              from "{_factory.RuntimeSchema}".runtime_outbox_messages
             where message_id = @id;
            """;
        command.Parameters.AddWithValue("id", messageId);
        await using var reader = await command.ExecuteReaderAsync();
        if (!await reader.ReadAsync())
        {
            return null;
        }
        var payload = reader.GetString(7);
        return $"status={reader.GetInt32(0)};attempts={reader.GetInt32(1)};last={reader.GetString(2)};terminal={reader.GetString(3)};contract={reader.GetString(4)};event={reader.GetString(5)};consumers={reader.GetString(6)};payload={payload[..Math.Min(400, payload.Length)]}";
    }

    private async Task<(string ContractId, string EventName, string Payload, int Status)?> ReadOutboxRowAsync(
        string messageId)
    {
        await using var connection = new NpgsqlConnection(_factory.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            select contract_id, event_name, convert_from(payload_utf8, 'UTF8'), status
              from "{_factory.RuntimeSchema}".runtime_outbox_messages
             where message_id = @id;
            """;
        command.Parameters.AddWithValue("id", messageId);
        await using var reader = await command.ExecuteReaderAsync();
        if (!await reader.ReadAsync())
        {
            return null;
        }
        return (reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetInt32(3));
    }

    private async Task EnableFeatureAsync(HttpClient admin, string tenantId, string feature)
    {
        // Feature management is host-context: the X-Tenant-Id header switches the frame to a
        // tenant and the endpoint rejects it. Reuse the admin token on a header-less client.
        var hostClient = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost")
        });
        hostClient.DefaultRequestHeaders.Authorization = admin.DefaultRequestHeaders.Authorization;
        var response = await hostClient.PutAsync(
            $"/api/features/tenant/{tenantId}/{feature}?value=true", new StringContent(string.Empty));
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    private async Task<(HttpClient Client, TokenResponse Login)> CreateAuthorizedClientAsync(
        HttpClient admin, string userName, string tenantId, IEnumerable<string> permissions)
    {
        var createUser = await admin.PostAsJsonAsync("/api/users", new
        {
            userName,
            email = $"{userName}@example.test",
            password = UserPassword,
            tenantId
        });
        createUser.StatusCode.Should().Be(HttpStatusCode.OK, await createUser.Content.ReadAsStringAsync());

        var (client, login) = await CreateAuthenticatedClientAsync(userName, UserPassword, tenantId);
        var subjectId = await GetSubjectIdAsync(client);
        foreach (var permission in permissions)
        {
            var grant = await admin.PostAsJsonAsync(
                $"/api/permission-grants/user/{subjectId}",
                new { permissionName = permission, scope = "Tenant", tenantId });
            grant.StatusCode.Should().Be(HttpStatusCode.OK, await grant.Content.ReadAsStringAsync());
        }
        return (client, login);
    }

    private static async Task<T> PostAsync<T>(HttpClient client, string route, object? body = null)
    {
        var response = body is null
            ? await client.PostAsync(route, null)
            : await client.PostAsJsonAsync(route, body);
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
