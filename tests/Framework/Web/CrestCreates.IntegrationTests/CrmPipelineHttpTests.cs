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
/// P2.2 acceptance: the CRM closure runs on the shared PalORM business schema —
/// lead qualify → convert (ERP customer link) → quote submit/accept → contract create/activate
/// (opportunity won) → terminate, plus the customer 360 aggregate and fail-closed transitions.
/// </summary>
public class CrmPipelineHttpTests : IClassFixture<EnterpriseManagementWebApplicationFactory>
{
    private const string HostTenantName = "host";
    private const string AdminPassword = "Admin123!";
    private const string UserPassword = "CrmUser123!";

    private static readonly string[] CrmPermissions =
    [
        "CrmLead.Create",
        "CrmLead.Get",
        "CrmLead.Search",
        "CrmLead.Qualify",
        "CrmLead.Convert",
        "CrmOpportunity.Get",
        "CrmOpportunity.Search",
        "CrmQuote.Create",
        "CrmQuote.Get",
        "CrmQuote.Search",
        "CrmQuote.Submit",
        "CrmQuote.Accept",
        "CrmContract.Create",
        "CrmContract.Get",
        "CrmContract.Search",
        "CrmContract.Activate",
        "CrmContract.Terminate",
        "CrmCustomer360.Get"
    ];

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly EnterpriseManagementWebApplicationFactory _factory;

    public CrmPipelineHttpTests(EnterpriseManagementWebApplicationFactory factory)
    {
        _factory = factory;
        _factory.EnsureSeedCompleteAsync().GetAwaiter().GetResult();
    }

    [Fact]
    public async Task Lead_to_contract_closure_and_customer_360()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var (admin, _) = await CreateAuthenticatedClientAsync("admin", AdminPassword, HostTenantName);
        var hostTenantId = await GetTenantIdAsync(admin);

        var userName = $"crm-user-{suffix}";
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
        foreach (var permission in CrmPermissions)
        {
            var grant = await admin.PostAsJsonAsync(
                $"/api/permission-grants/user/{subjectId}",
                new { permissionName = permission, scope = "Tenant", tenantId = hostTenantId });
            grant.StatusCode.Should().Be(HttpStatusCode.OK, await grant.Content.ReadAsStringAsync());
        }

        var customers = await GetAsync<DynamicApiResponse<List<CustomerDto>>>(admin, "/api/customer/all");
        var customer = customers!.Data!.Single(entry => entry.Code == "CUS-001");

        var leadCode = $"CRM-T-{suffix}";
        var lead = await PostAsync<CrmLeadDto>(client, "/api/crm-pipeline/leads", new
        {
            code = leadCode,
            name = "P2.2 线索",
            source = "官网",
            contactName = "赵工",
            contactPhone = "13900000002"
        });
        lead.Status.Should().Be(CrmLeadStatus.New);

        var qualified = await PostAsync<CrmLeadDto>(client, $"/api/crm-pipeline/leads/{lead.Id}/qualify");
        qualified.Status.Should().Be(CrmLeadStatus.Qualified);

        (await client.PostAsync($"/api/crm-pipeline/leads/{lead.Id}/qualify", null)).StatusCode.Should()
            .Be(HttpStatusCode.BadRequest, "a qualified lead cannot qualify twice");

        var opportunity = await PostAsync<CrmOpportunityDto>(
            client, $"/api/crm-pipeline/leads/{lead.Id}/convert",
            new { customerId = customer.Id, estimatedAmount = 88000m });
        opportunity.Code.Should().Be("OPP-" + leadCode);
        opportunity.Status.Should().Be(CrmOpportunityStatus.Open);
        opportunity.CustomerId.Should().Be(customer.Id);

        var convertedLead = await GetAsync<DynamicApiResponse<CrmLeadDto>>(
            client, $"/api/crm-pipeline/leads/{lead.Id}");
        convertedLead!.Data!.Status.Should().Be(CrmLeadStatus.Converted);
        convertedLead.Data!.OpportunityId.Should().Be(opportunity.Id);

        var quoteNumber = $"QT-{suffix}";
        var draftQuote = await PostAsync<CrmQuoteDto>(client, "/api/crm-sales/quotes", new
        {
            quoteNumber,
            opportunityId = opportunity.Id,
            amount = 88000m,
            validUntil = DateTime.UtcNow.AddDays(14)
        });
        draftQuote.Status.Should().Be(CrmQuoteStatus.Draft);

        (await client.PostAsJsonAsync("/api/crm-sales/contracts", new
        {
            contractNumber = $"CT-DRAFT-{suffix}",
            quoteId = draftQuote.Id
        })).StatusCode.Should().Be(HttpStatusCode.BadRequest, "contracts require an accepted quote");

        var submitted = await PostAsync<CrmQuoteDto>(client, $"/api/crm-sales/quotes/{draftQuote.Id}/submit");
        submitted.Status.Should().Be(CrmQuoteStatus.Submitted);
        var accepted = await PostAsync<CrmQuoteDto>(client, $"/api/crm-sales/quotes/{draftQuote.Id}/accept");
        accepted.Status.Should().Be(CrmQuoteStatus.Accepted);

        var contract = await PostAsync<CrmContractDto>(client, "/api/crm-sales/contracts", new
        {
            contractNumber = $"CT-{suffix}",
            quoteId = accepted.Id
        });
        contract.Status.Should().Be(CrmContractStatus.Draft);
        contract.Amount.Should().Be(88000m);
        contract.OpportunityId.Should().Be(opportunity.Id);

        var activeContract = await PostAsync<CrmContractDto>(client, $"/api/crm-sales/contracts/{contract.Id}/activate");
        activeContract.Status.Should().Be(CrmContractStatus.Active);
        activeContract.SignedAt.Should().NotBeNull();

        var wonOpportunity = await GetAsync<DynamicApiResponse<CrmOpportunityDto>>(
            client, $"/api/crm-pipeline/opportunities/{opportunity.Id}");
        wonOpportunity!.Data!.Status.Should().Be(CrmOpportunityStatus.Won,
            "contract activation wins the opportunity");

        var terminated = await PostAsync<CrmContractDto>(client, $"/api/crm-sales/contracts/{contract.Id}/terminate");
        terminated.Status.Should().Be(CrmContractStatus.Terminated);
        (await client.PostAsync($"/api/crm-sales/contracts/{contract.Id}/activate", null)).StatusCode.Should()
            .Be(HttpStatusCode.BadRequest, "a terminated contract cannot activate again");

        var quotes = await GetAsync<DynamicApiResponse<List<CrmQuoteDto>>>(
            client, $"/api/crm-sales/quotes?opportunityId={opportunity.Id}");
        quotes!.Data!.Select(quote => quote.QuoteNumber).Should().Contain(quoteNumber);

        var customer360 = await GetAsync<DynamicApiResponse<CrmCustomer360Dto>>(
            client, $"/api/crm-customer360/{customer.Id}");
        customer360!.Data!.Code.Should().Be("CUS-001");
        customer360.Data!.Opportunities.Select(entry => entry.Code).Should()
            .Contain(new[] { "OPP-" + leadCode, "CRM-OPP-0001" }, "seeded and converted opportunities are aggregated");
        customer360.Data!.Quotes.Select(entry => entry.QuoteNumber).Should()
            .Contain(new[] { quoteNumber, "CRM-QT-0001" });
        customer360.Data!.Contracts.Select(entry => entry.ContractNumber).Should().Contain($"CT-{suffix}");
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
