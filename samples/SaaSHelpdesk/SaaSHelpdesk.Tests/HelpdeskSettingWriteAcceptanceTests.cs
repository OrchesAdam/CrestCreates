using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using CrestCreates.Domain.Permission;
using CrestCreates.Security.Abstractions;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using SaaSHelpdesk.EntityFrameworkCore;
using Xunit;

namespace SaaSHelpdesk.Tests;

public class HelpdeskSettingWriteAcceptanceTests : BaseTest
{
    private const string SettingName = "SaaSHelpdesk.AutoCloseTicketsDays";

    public HelpdeskSettingWriteAcceptanceTests(Fixtures.HelpdeskWebApplicationFactory factory)
        : base(factory)
    {
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("3651")]
    [InlineData("not-an-integer")]
    public async Task Invalid_business_setting_is_rejected_by_the_formal_write_entry(string value)
    {
        var (client, _) = await CreateAuthenticatedAdminClientAsync();
        await DeleteSettingAsync(client);

        var response = await PutSettingAsync(client, value);
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, body);
        body.Should().Contain(SettingName);
        (await ReadOverrideAsync()).Should().BeNull("a rejected value must not be persisted");
    }

    [Theory]
    [InlineData("0")]
    [InlineData("1")]
    [InlineData("45")]
    [InlineData("3650")]
    public async Task Valid_business_setting_is_persisted_through_setting_management(string value)
    {
        var (client, _) = await CreateAuthenticatedAdminClientAsync();
        await DeleteSettingAsync(client);
        try
        {
            var response = await PutSettingAsync(client, value);
            response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
            (await ReadOverrideAsync()).Should().Be(value);

            var read = await client.GetAsync("/api/settings/current-tenant?groupName=Ticket");
            read.StatusCode.Should().Be(HttpStatusCode.OK, await read.Content.ReadAsStringAsync());
            (await read.Content.ReadAsStringAsync()).Should().Contain(value);
        }
        finally
        {
            await DeleteSettingAsync(client);
        }
    }

    [Theory]
    [InlineData("SaaSHelpdesk.AutoCloseTicketsDays")]
    [InlineData("SaaSHelpdesk.DefaultSLAResponseHours")]
    [InlineData("SaaSHelpdesk.DefaultSLAResolutionHours")]
    public async Task Ticket_and_sla_settings_accept_zero_and_reject_negative_values(string settingName)
    {
        var (client, _) = await CreateAuthenticatedAdminClientAsync();
        await DeleteSettingAsync(client, settingName);
        try
        {
            (await PutSettingAsync(client, settingName, "0")).StatusCode.Should().Be(HttpStatusCode.OK);
            (await PutSettingAsync(client, settingName, "-1")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        }
        finally
        {
            await DeleteSettingAsync(client, settingName);
        }
    }

    [Fact]
    public async Task Setting_write_requires_setting_management_permission()
    {
        var userId = await CreatePlainUserAsync();
        var (client, _) = await CreateAuthenticatedClientAsync(UserName(userId), "Agent123!", HostTenantId);

        var response = await PutSettingAsync(client, "45");
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, body);
        body.Should().Contain("SettingManagement.Manage");
        (await ReadOverrideAsync()).Should().BeNull();
    }

    private static Task<HttpResponseMessage> PutSettingAsync(HttpClient client, string value)
        => PutSettingAsync(client, SettingName, value);

    private static Task<HttpResponseMessage> PutSettingAsync(HttpClient client, string settingName, string value)
        => client.PutAsync($"/api/settings/current-tenant/{settingName}",
            new StringContent($$"""{"value":"{{value}}"}""", Encoding.UTF8, "application/json"));

    private static Task DeleteSettingAsync(HttpClient client)
        => DeleteSettingAsync(client, SettingName);

    private static Task DeleteSettingAsync(HttpClient client, string settingName)
        => client.DeleteAsync($"/api/settings/current-tenant/{settingName}");

    private async Task<string?> ReadOverrideAsync()
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HelpdeskDbContext>();
        var tenantId = (await db.Tenants.AsNoTracking().SingleAsync(entry => entry.Name == HostTenantId)).Id.ToString();
        var setting = await db.SettingValues.AsNoTracking().SingleOrDefaultAsync(entry =>
            entry.Name == SettingName && entry.Scope == CrestCreates.Domain.Shared.Settings.SettingScope.Tenant &&
            entry.TenantId == tenantId);
        return setting?.Value;
    }

    private async Task<Guid> CreatePlainUserAsync()
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HelpdeskDbContext>();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
        var tenantId = (await db.Tenants.AsNoTracking().SingleAsync(entry => entry.Name == HostTenantId)).Id.ToString();
        var user = new User(Guid.NewGuid(), "setting_" + Guid.NewGuid().ToString("N")[..10],
            $"setting_{Guid.NewGuid():N}@helpdesk.test", tenantId)
        {
            PasswordHash = hasher.HashPassword("Agent123!"),
            IsActive = true,
            IsSuperAdmin = false,
            CreationTime = DateTime.UtcNow,
            LastPasswordChangeTime = DateTime.UtcNow,
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user.Id;
    }

    private string UserName(Guid userId)
    {
        using var scope = Factory.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<HelpdeskDbContext>().Users.AsNoTracking()
            .Single(entry => entry.Id == userId).UserName!;
    }
}
