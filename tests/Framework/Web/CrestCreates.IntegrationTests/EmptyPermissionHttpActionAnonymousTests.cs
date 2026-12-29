using System;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace CrestCreates.IntegrationTests;

/// <summary>
/// L11-01: HTTP actions published with no explicit permission list still require an authenticated
/// identity unless they explicitly declare Context=Anonymous. These endpoints previously emitted
/// no endpoint authorization requirement and relied solely on service-level checks.
/// </summary>
public class EmptyPermissionHttpActionAnonymousTests : IClassFixture<EnterpriseManagementWebApplicationFactory>
{
    private readonly EnterpriseManagementWebApplicationFactory _factory;

    public EmptyPermissionHttpActionAnonymousTests(EnterpriseManagementWebApplicationFactory factory)
    {
        _factory = factory;
        _factory.EnsureSeedCompleteAsync().GetAwaiter().GetResult();
    }

    [Theory]
    [InlineData("GET", "/api/settings/current", null)]
    [InlineData("GET", "/api/settings/current-user", null)]
    [InlineData("PUT", "/api/settings/current-user/App.DisplayName", "{\"value\":\"Anonymous\"}")]
    [InlineData("DELETE", "/api/settings/current-user/App.DisplayName", null)]
    [InlineData("GET", "/api/permission-grants/me", null)]
    [InlineData("POST", "/api/users/{userId}/change-password", "{\"currentPassword\":\"Old123!\",\"newPassword\":\"New123!\"}")]
    [InlineData("GET", "/api/features/enabled/Identity.UserCreationEnabled", null)]
    public async Task Anonymous_requests_to_empty_permission_actions_are_challenged(
        string method, string route, string? body)
    {
        route = route.Replace("{userId}", Guid.NewGuid().ToString("D"), StringComparison.Ordinal);
        using var client = CreateTenantClient("host");
        using var request = new HttpRequestMessage(new HttpMethod(method), route);
        if (body is not null)
        {
            request.Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
        }

        using var response = await client.SendAsync(request);
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData("approve")]
    [InlineData("reject")]
    public async Task Anonymous_approval_decisions_are_challenged(string decision)
    {
        using var client = CreateTenantClient("host");
        using var response = await client.PostAsync(
            $"/api/approval-center/tasks/{Guid.NewGuid():D}/{decision}",
            new StringContent("{\"comment\":\"anonymous\"}", System.Text.Encoding.UTF8, "application/json"));
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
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
}
