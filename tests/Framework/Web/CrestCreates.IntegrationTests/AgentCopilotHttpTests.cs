using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.DynamicApi;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace CrestCreates.IntegrationTests;

/// <summary>
/// P3.2 acceptance: the scripted ERP Copilot runs through the framework Agent chat runtime
/// (session/run REST + SSE) and executes the sample business tool catalog deterministically.
/// </summary>
public class AgentCopilotHttpTests : IClassFixture<EnterpriseManagementWebApplicationFactory>
{
    private const string HostTenantName = "host";
    private const string AdminPassword = "Admin123!";
    private const string UserPassword = "CopilotUser123!";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly EnterpriseManagementWebApplicationFactory _factory;

    public AgentCopilotHttpTests(EnterpriseManagementWebApplicationFactory factory)
    {
        _factory = factory;
        _factory.EnsureSeedCompleteAsync().GetAwaiter().GetResult();
    }

    [Fact]
    public async Task Dashboard_task_runs_tool_and_records_answer()
    {
        var (client, _) = await CreateAuthenticatedClientAsync("admin", AdminPassword, HostTenantName);
        var session = await PostAsync<AgentSessionDto>(client, "/api/agent-sessions",
            new { title = "看板汇总" });

        var detail = await PostAsync<AgentSessionDetailDto>(
            client, $"/api/agent-sessions/{session.Id}/messages", new { content = "请汇总本月经营看板" });

        detail.Session.Status.Should().Be("completed");
        detail.Run.Should().NotBeNull();
        detail.Run!.Status.Should().Be("returned");
        detail.Run.ResultCode.Should().Be("CopilotAnswer");
        var toolMessage = detail.Messages.Single(message => message.Role == "tool");
        toolMessage.ToolName.Should().Be("erp.dashboard.summary");
        toolMessage.Content.Should().Contain("pendingRequisitions");
        detail.Messages.Last().Role.Should().Be("assistant");
        detail.Messages.Last().Content.Should().Contain("经营看板");

        var sessions = await GetAsync<List<AgentSessionDto>>(client, "/api/agent-sessions");
        sessions!.Should().Contain(entry => entry.Id == session.Id && entry.Status == "completed");
    }

    [Fact]
    public async Task Stock_task_records_the_tool_observation()
    {
        var (client, _) = await CreateAuthenticatedClientAsync("admin", AdminPassword, HostTenantName);
        var session = await PostAsync<AgentSessionDto>(client, "/api/agent-sessions",
            new { title = "库存查询" });

        var detail = await PostAsync<AgentSessionDetailDto>(
            client, $"/api/agent-sessions/{session.Id}/messages", new { content = "查一下当前库存" });

        detail.Session.Status.Should().Be("completed");
        var toolMessage = detail.Messages.Single(message => message.Role == "tool");
        toolMessage.ToolName.Should().Be("erp.stock.balances");
        toolMessage.Content.Should().Contain("\"count\"");
    }

    [Fact]
    public async Task Sessions_are_owner_scoped_and_permission_guarded()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var (admin, _) = await CreateAuthenticatedClientAsync("admin", AdminPassword, HostTenantName);
        var tenantId = await GetTenantIdAsync(admin);
        var session = await PostAsync<AgentSessionDto>(admin, "/api/agent-sessions",
            new { title = $"隔离会话 {suffix}" });

        var anonymous = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost")
        });
        var anonymousResponse = await anonymous.GetAsync($"/api/agent-sessions/{session.Id}");
        anonymousResponse.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var userName = $"copilot-user-{suffix}";
        await CreateUserAsync(admin, userName, tenantId);
        var (outsider, _) = await CreateAuthenticatedClientAsync(userName, UserPassword, tenantId);

        var denied = await outsider.GetAsync($"/api/agent-sessions/{session.Id}");
        denied.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var subjectId = await GetSubjectIdAsync(outsider);
        foreach (var permission in new[]
                 {
                     "AgentChat.SessionSearch",
                     "AgentChat.SessionCreate",
                     "AgentChat.SessionUse"
                 })
        {
            await GrantAsync(admin, subjectId, permission, tenantId);
        }

        var hidden = await outsider.GetAsync($"/api/agent-sessions/{session.Id}");
        hidden.StatusCode.Should().Be(HttpStatusCode.NotFound);
        var ownList = await GetAsync<List<AgentSessionDto>>(outsider, "/api/agent-sessions");
        ownList!.Should().NotContain(entry => entry.Id == session.Id);
    }

    [Fact]
    public async Task Tool_execution_requires_the_actor_business_permission()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var (admin, _) = await CreateAuthenticatedClientAsync("admin", AdminPassword, HostTenantName);
        var tenantId = await GetTenantIdAsync(admin);

        var userName = $"copilot-no-tool-{suffix}";
        await CreateUserAsync(admin, userName, tenantId);
        var (limited, _) = await CreateAuthenticatedClientAsync(userName, UserPassword, tenantId);
        var subjectId = await GetSubjectIdAsync(limited);
        foreach (var permission in new[]
                 {
                     "AgentChat.SessionSearch",
                     "AgentChat.SessionCreate",
                     "AgentChat.SessionUse"
                 })
        {
            await GrantAsync(admin, subjectId, permission, tenantId);
        }

        var session = await PostAsync<AgentSessionDto>(limited, "/api/agent-sessions",
            new { title = "无业务权限" });
        var detail = await PostAsync<AgentSessionDetailDto>(
            limited, $"/api/agent-sessions/{session.Id}/messages", new { content = "请汇总本月经营看板" });

        detail.Session.Status.Should().Be("completed");
        var toolMessage = detail.Messages.Single(message => message.Role == "tool");
        toolMessage.ToolName.Should().Be("erp.dashboard.summary");
        toolMessage.Content.Should().Contain("TOOL_FORBIDDEN");
        toolMessage.Content.Should().NotContain("pendingRequisitions",
            "the tool must not reach the business query without its permission");
    }

    [Fact]
    public async Task Tool_execution_allows_actor_with_the_business_permission()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var (admin, _) = await CreateAuthenticatedClientAsync("admin", AdminPassword, HostTenantName);
        var tenantId = await GetTenantIdAsync(admin);

        var userName = $"copilot-dashboard-{suffix}";
        await CreateUserAsync(admin, userName, tenantId);
        var (limited, _) = await CreateAuthenticatedClientAsync(userName, UserPassword, tenantId);
        var subjectId = await GetSubjectIdAsync(limited);
        foreach (var permission in new[]
                 {
                     "AgentChat.SessionSearch",
                     "AgentChat.SessionCreate",
                     "AgentChat.SessionUse",
                     "Dashboard.Get"
                 })
        {
            await GrantAsync(admin, subjectId, permission, tenantId);
        }

        var session = await PostAsync<AgentSessionDto>(limited, "/api/agent-sessions",
            new { title = "有业务权限" });
        var detail = await PostAsync<AgentSessionDetailDto>(
            limited, $"/api/agent-sessions/{session.Id}/messages", new { content = "请汇总本月经营看板" });

        detail.Session.Status.Should().Be("completed");
        var toolMessage = detail.Messages.Single(message => message.Role == "tool");
        toolMessage.ToolName.Should().Be("erp.dashboard.summary");
        toolMessage.Content.Should().Contain("pendingRequisitions");
        toolMessage.Content.Should().NotContain("TOOL_FORBIDDEN");
    }

    [Fact]
    public async Task Conditional_stock_tool_permissions_are_enforced()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var (admin, _) = await CreateAuthenticatedClientAsync("admin", AdminPassword, HostTenantName);
        var tenantId = await GetTenantIdAsync(admin);

        var userName = $"copilot-stock-{suffix}";
        await CreateUserAsync(admin, userName, tenantId);
        var (limited, _) = await CreateAuthenticatedClientAsync(userName, UserPassword, tenantId);
        var subjectId = await GetSubjectIdAsync(limited);
        foreach (var permission in new[]
                 {
                     "AgentChat.SessionSearch",
                     "AgentChat.SessionCreate",
                     "AgentChat.SessionUse",
                     "CrmLead.Search",
                     "MesProductionOrder.Search",
                     "StockBalance.Search",
                     "OaAnnouncement.Create"
                 })
        {
            await GrantAsync(admin, subjectId, permission, tenantId);
        }

        var session = await PostAsync<AgentSessionDto>(limited, "/api/agent-sessions",
            new { title = "交付风险条件权限" });
        var detail = await PostAsync<AgentSessionDetailDto>(
            limited, $"/api/agent-sessions/{session.Id}/messages", new { content = "分析订单交付风险" });

        detail.Session.Status.Should().Be("waiting-approval");
        detail.Messages.Where(message => message.Role == "tool").Select(message => message.ToolName)
            .Should().Contain(["erp.crm.leads", "erp.mes.production-orders", "erp.stock.balances"]);
        var stockMessage = detail.Messages.Single(message =>
            message.Role == "tool" && message.ToolName == "erp.stock.balances");
        stockMessage.Content.Should().Contain("TOOL_FORBIDDEN",
            "the delivery check requires SalesOrder.Search");
    }

    [Fact]
    public async Task Session_memory_is_recorded_and_recalled_by_the_next_run()
    {
        var (client, _) = await CreateAuthenticatedClientAsync("admin", AdminPassword, HostTenantName);
        var session = await PostAsync<AgentSessionDto>(client, "/api/agent-sessions",
            new { title = "记忆会话" });

        var first = await PostAsync<AgentSessionDetailDto>(
            client, $"/api/agent-sessions/{session.Id}/messages", new { content = "查一下当前库存" });
        first.Session.Status.Should().Be("completed");
        first.Messages.Should().NotContain(message =>
            message.Role == "system" && message.Content.Contains("Agent.Memory"));

        var second = await PostAsync<AgentSessionDetailDto>(
            client, $"/api/agent-sessions/{session.Id}/messages", new { content = "再查一次库存" });
        second.Session.Status.Should().Be("completed");
        var recalled = second.Messages.Single(message =>
            message.Role == "system" && message.Content.StartsWith("会话记忆（Agent.Memory）", StringComparison.Ordinal));
        recalled.Content.Should().Contain("查一下当前库存");
        recalled.Content.Should().Contain("erp.stock.balances");
        recalled.Content.Should().Contain("CopilotAnswer");
        second.Messages.Count(message =>
                message.Role == "system" && message.Content.StartsWith("会话记忆（Agent.Memory）", StringComparison.Ordinal))
            .Should().Be(1, "each turn recalls the memory exactly once");
    }

    [Fact]
    public async Task Sse_stream_emits_message_events_for_a_turn()
    {
        var (admin, _) = await CreateAuthenticatedClientAsync("admin", AdminPassword, HostTenantName);
        var session = await PostAsync<AgentSessionDto>(admin, "/api/agent-sessions",
            new { title = "事件流" });

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/agent-sessions/{session.Id}/events");
        request.Headers.Authorization = admin.DefaultRequestHeaders.Authorization;
        request.Headers.Add("X-Tenant-Id", HostTenantName);
        using var response = await admin.SendAsync(
            request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.Should().Be("text/event-stream");

        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
        using var reader = new StreamReader(stream);
        var connected = await reader.ReadLineAsync(timeout.Token);
        connected.Should().Be(": connected");

        var detail = await PostAsync<AgentSessionDetailDto>(
            admin, $"/api/agent-sessions/{session.Id}/messages", new { content = "查库存" });
        detail.Session.Status.Should().Be("completed");

        var eventTypes = new List<string>();
        while (!timeout.IsCancellationRequested && eventTypes.Count < 8)
        {
            var line = await reader.ReadLineAsync(timeout.Token);
            if (line is null)
            {
                break;
            }

            if (line.StartsWith("event: ", StringComparison.Ordinal))
            {
                eventTypes.Add(line[7..].Trim());
                if (eventTypes.Contains("run.completed"))
                {
                    break;
                }
            }
        }

        eventTypes.Should().Contain("message.added");
        eventTypes.Should().Contain("run.completed");
    }

    private async Task CreateUserAsync(HttpClient admin, string userName, string tenantId)
    {
        var response = await admin.PostAsJsonAsync("/api/users", new
        {
            userName,
            email = $"{userName}@example.test",
            password = UserPassword,
            tenantId
        });
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    private static async Task GrantAsync(HttpClient admin, string subjectId, string permission, string tenantId)
    {
        var grant = await admin.PostAsJsonAsync($"/api/permission-grants/user/{subjectId}",
            new { permissionName = permission, scope = "Tenant", tenantId });
        grant.StatusCode.Should().Be(HttpStatusCode.OK, await grant.Content.ReadAsStringAsync());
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
        return (await ReadAsync<DynamicApiResponse<T>>(response))!.Data;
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
        => await GetClaimAsync(client, "tenantid");

    private static async Task<string> GetSubjectIdAsync(HttpClient client)
        => await GetClaimAsync(client, "sub");

    private static async Task<string> GetClaimAsync(HttpClient client, string claim)
    {
        var response = await client.GetAsync("/connect/userinfo");
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.GetProperty(claim).GetString()!;
    }

    private static async Task<T?> ReadAsync<T>(HttpResponseMessage response)
        => await response.Content.ReadFromJsonAsync<T>(JsonOptions);

    private sealed class TokenResponse
    {
        [JsonPropertyName("access_token")]
        public string AccessToken { get; set; } = string.Empty;
    }

    private sealed class AgentSessionDto
    {
        public Guid Id { get; set; }
        public string Title { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public Guid? CurrentRunId { get; set; }
    }

    private sealed class AgentMessageDto
    {
        public Guid Id { get; set; }
        public string Role { get; set; } = string.Empty;
        public string Content { get; set; } = string.Empty;
        public string? ToolName { get; set; }
    }

    private sealed class AgentRunDto
    {
        public Guid RunId { get; set; }
        public string Status { get; set; } = string.Empty;
        public string? ResultCode { get; set; }
    }

    private sealed class AgentApprovalDto
    {
        public Guid ApprovalId { get; set; }
        public string ToolName { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
    }

    private sealed class AgentSessionDetailDto
    {
        public AgentSessionDto Session { get; set; } = new();
        public List<AgentMessageDto> Messages { get; set; } = [];
        public AgentRunDto? Run { get; set; }
        public List<AgentApprovalDto> Approvals { get; set; } = [];
    }
}
