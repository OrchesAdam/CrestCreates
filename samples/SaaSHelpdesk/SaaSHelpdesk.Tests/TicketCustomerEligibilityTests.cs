using Microsoft.EntityFrameworkCore;
using SaaSHelpdesk.Domain.Entities;
using SaaSHelpdesk.Domain.Shared.Enums;
using SaaSHelpdesk.EntityFrameworkCore;

namespace SaaSHelpdesk.Tests;

/// <summary>
/// S5 customer eligibility regressions: the staff POST /api/ticket entry enforces the same shared
/// domain invariant as the customer portal (existence, active flag, tenant match) before any ticket
/// row is written. Rejections are asserted with a zero-write control on the same database.
/// </summary>
public sealed class TicketCustomerEligibilityTests : BaseTest
{
    public TicketCustomerEligibilityTests(Fixtures.HelpdeskWebApplicationFactory factory)
        : base(factory)
    {
    }

    [Fact]
    public async Task Backend_create_rejects_a_missing_customer_without_writing_a_ticket()
    {
        var (client, _) = await CreateAuthenticatedAdminClientAsync();
        using var clientDisposable = client;
        var before = await CountTicketsAsync();

        var response = await PostTicketAsync(client, Guid.NewGuid());

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, await response.Content.ReadAsStringAsync());
        (await CountTicketsAsync()).Should().Be(before);
    }

    [Fact]
    public async Task Backend_create_rejects_an_inactive_customer_without_writing_a_ticket()
    {
        var customerId = await CreateCustomerAsync(deactivate: true);
        var (client, _) = await CreateAuthenticatedAdminClientAsync();
        using var clientDisposable = client;
        var before = await CountTicketsAsync();

        var response = await PostTicketAsync(client, customerId);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, await response.Content.ReadAsStringAsync());
        (await CountTicketsAsync()).Should().Be(before);
    }

    [Fact]
    public async Task Backend_create_rejects_a_cross_tenant_customer_without_writing_a_ticket()
    {
        var customerId = await CreateCustomerAsync(foreignTenant: true);
        var (client, _) = await CreateAuthenticatedAdminClientAsync();
        using var clientDisposable = client;
        var before = await CountTicketsAsync();

        var response = await PostTicketAsync(client, customerId);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, await response.Content.ReadAsStringAsync());
        (await CountTicketsAsync()).Should().Be(before);
    }

    [Fact]
    public async Task Backend_create_accepts_an_eligible_customer()
    {
        var customerId = await CreateCustomerAsync();
        var (client, _) = await CreateAuthenticatedAdminClientAsync();
        using var clientDisposable = client;

        var response = await PostTicketAsync(client, customerId);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        document.RootElement.GetProperty("data").GetProperty("customerId").GetGuid().Should().Be(customerId);
    }

    private static async Task<HttpResponseMessage> PostTicketAsync(HttpClient client, Guid customerId)
        => await client.PostAsync("/api/ticket", new StringContent(
            $$"""
              {"title":"eligibility ticket","description":"customer eligibility regression",
               "priority":2,"type":2,"customerId":"{{customerId}}"}
              """,
            Encoding.UTF8,
            "application/json"));

    private async Task<Guid> CreateCustomerAsync(bool deactivate = false, bool foreignTenant = false)
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HelpdeskDbContext>();
        var tenantId = foreignTenant
            ? Guid.NewGuid()
            : (await db.Tenants.AsNoTracking().SingleAsync(tenant => tenant.Name == "host")).Id;
        var customer = new Customer(
            Guid.NewGuid(),
            $"Eligibility {Guid.NewGuid():N}"[..20],
            $"eligibility_{Guid.NewGuid():N}@helpdesk.test",
            tenantId);
        if (deactivate)
        {
            customer.Deactivate();
        }

        db.Customers.Add(customer);
        await db.SaveChangesAsync();
        return customer.Id;
    }

    private async Task<int> CountTicketsAsync()
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HelpdeskDbContext>();
        return await db.Tickets.CountAsync();
    }
}