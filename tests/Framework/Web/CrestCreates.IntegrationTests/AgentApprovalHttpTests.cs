using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Scheduling.Jobs;
using EnterpriseManagement.Application.Jobs;
using EnterpriseManagement.Domain.Shared.Constants;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CrestCreates.IntegrationTests;

/// <summary>
/// P3.3 acceptance: high-risk Copilot writes suspend the run as a HumanTask, the approval center
/// decides it (the Agent cannot self-approve), and the outbox consumer resumes the run. Also
/// covers the proactive low-stock scan producing deduplicated replenishment drafts.
/// </summary>
public class AgentApprovalHttpTests : IClassFixture<EnterpriseManagementWebApplicationFactory>
{
    private const string HostTenantName = "host";
    private const string AdminPassword = "Admin123!";
    private const string OaApproverName = "oa-approver";
    private const string OaApproverPassword = "OaApprover#2026";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly EnterpriseManagementWebApplicationFactory _factory;

    public AgentApprovalHttpTests(EnterpriseManagementWebApplicationFactory factory)
    {
        _factory = factory;
        _factory.EnsureSeedCompleteAsync().GetAwaiter().GetResult();
    }

    [Fact]
    public async Task Approved_high_risk_tool_resumes_and_creates_the_draft()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var (admin, _) = await CreateAuthenticatedClientAsync("admin", AdminPassword, HostTenantName);
        var adminSubjectId = await GetSubjectIdAsync(admin);
        await EnsureLowStockAsync(admin);
        var session = await PostAsync<AgentSessionDto>(admin, "/api/agent-sessions",
            new { title = $"请购审批 {suffix}" });

        var waiting = await PostAsync<AgentSessionDetailDto>(
            admin, $"/api/agent-sessions/{session.Id}/messages",
            new { content = $"起草补货请购 P3-{suffix}" });
        waiting.Session.Status.Should().Be("waiting-approval");
        var approval = waiting.Approvals.Single(entry => entry.Status == "pending");
        approval.ToolName.Should().Be("erp.requisition.draft");

        // The Agent must not approve its own request through the framework surface.
        var selfDecision = await admin.PostAsJsonAsync($"/api/agent-approvals/{approval.ApprovalId}/decide",
            new { approved = true, comment = "自批" });
        selfDecision.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var (approver, _) = await CreateAuthenticatedClientAsync(OaApproverName, OaApproverPassword, HostTenantName);
        var task = await FindAgentTaskAsync(approver, approval.ApprovalId);
        task.RequesterId.Should().Be(adminSubjectId);
        var decided = await approver.PostAsJsonAsync($"/api/approval-center/tasks/{task.HumanTaskId}/approve",
            new { comment = "同意补货" });
        decided.StatusCode.Should().Be(HttpStatusCode.OK, await decided.Content.ReadAsStringAsync());

        var completed = await WaitForSessionStatusAsync(admin, session.Id, "completed", TimeSpan.FromSeconds(30));
        completed.Approvals.Single(entry => entry.ApprovalId == approval.ApprovalId)
            .Status.Should().Be("approved");
        var tool = completed.Messages.Single(message =>
            message.Role == "tool" && message.ToolName == "erp.requisition.draft");
        tool.Content.Should().Contain("REQUISITION_DRAFTED");

        var requisitions = await GetAsync<List<RequisitionDto>>(admin, "/api/purchase-requisitions/all");
        var draft = requisitions!.Single(entry => entry.Notes != null && entry.Notes.Contains(suffix));
        draft.Status.Should().Be("Draft");
        draft.RequesterId.Should().Be(adminSubjectId);
        draft.Number.Should().StartWith("PR-AI-");

        var audits = await GetAsync<AuditPageDto>(admin,
            "/api/audit-logs?httpMethod=AGENT&pageIndex=0&pageSize=100");
        audits!.Items.Should().Contain(entry =>
            entry.ServiceName == ErpContractIds.AgentToolAuditAction
            && entry.MethodName == "erp.requisition.draft");
        audits.Items.Should().Contain(entry =>
            entry.ServiceName == ErpContractIds.AgentApprovalAuditAction
            && entry.MethodName == ErpContractIds.AgentApprovalRequiredAction);
        audits.Items.Should().Contain(entry =>
            entry.ServiceName == ErpContractIds.AgentApprovalAuditAction
            && entry.MethodName == ErpContractIds.AgentApprovalDecidedAction);
    }

    [Fact]
    public async Task Non_super_high_risk_tool_resumes_with_actor_directory_permissions()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var (admin, _) = await CreateAuthenticatedClientAsync("admin", AdminPassword, HostTenantName);
        var tenantId = await GetTenantIdAsync(admin);
        await EnsureLowStockAsync(admin);

        var userName = $"copilot-requester-{suffix}";
        const string requesterPassword = "CopilotRequester123!";
        await CreateUserAsync(admin, userName, tenantId);
        var (requester, _) = await CreateAuthenticatedClientAsync(userName, requesterPassword, tenantId);
        var requesterSubjectId = await GetSubjectIdAsync(requester);
        foreach (var permission in new[]
                 {
                     "AgentChat.SessionSearch",
                     "AgentChat.SessionCreate",
                     "AgentChat.SessionUse",
                     "StockBalance.Search",
                     "PurchaseOrder.Search",
                     "PurchaseRequisition.Create"
                 })
        {
            await GrantAsync(admin, requesterSubjectId, permission, tenantId);
        }

        var session = await PostAsync<AgentSessionDto>(requester, "/api/agent-sessions",
            new { title = $"请购审批 {suffix}" });
        var waiting = await PostAsync<AgentSessionDetailDto>(
            requester, $"/api/agent-sessions/{session.Id}/messages",
            new { content = $"起草补货请购 P4-{suffix}" });
        waiting.Session.Status.Should().Be("waiting-approval");
        var approval = waiting.Approvals.Single(entry => entry.Status == "pending");

        var (approver, _) = await CreateAuthenticatedClientAsync(OaApproverName, OaApproverPassword, HostTenantName);
        var task = await FindAgentTaskAsync(approver, approval.ApprovalId);
        var decided = await approver.PostAsJsonAsync($"/api/approval-center/tasks/{task.HumanTaskId}/approve",
            new { comment = "同意补货" });
        decided.StatusCode.Should().Be(HttpStatusCode.OK, await decided.Content.ReadAsStringAsync());

        var completed = await WaitForSessionStatusAsync(requester, session.Id, "completed", TimeSpan.FromSeconds(30));
        var tool = completed.Messages.Single(message =>
            message.Role == "tool" && message.ToolName == "erp.requisition.draft");
        tool.Content.Should().Contain("REQUISITION_DRAFTED");
        var requisitions = await GetAsync<List<RequisitionDto>>(admin, "/api/purchase-requisitions/all");
        requisitions!.Should().Contain(entry => entry.Notes != null && entry.Notes.Contains(suffix));
    }

    [Fact]
    public async Task Rejected_approval_skips_the_draft()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var (admin, _) = await CreateAuthenticatedClientAsync("admin", AdminPassword, HostTenantName);
        await EnsureLowStockAsync(admin);
        var session = await PostAsync<AgentSessionDto>(admin, "/api/agent-sessions",
            new { title = $"请购驳回 {suffix}" });
        var waiting = await PostAsync<AgentSessionDetailDto>(
            admin, $"/api/agent-sessions/{session.Id}/messages",
            new { content = $"起草补货请购 R-{suffix}" });
        var approval = waiting.Approvals.Single(entry => entry.Status == "pending");

        var (approver, _) = await CreateAuthenticatedClientAsync(OaApproverName, OaApproverPassword, HostTenantName);
        var task = await FindAgentTaskAsync(approver, approval.ApprovalId);
        var decided = await approver.PostAsJsonAsync($"/api/approval-center/tasks/{task.HumanTaskId}/reject",
            new { comment = "预算不足，暂缓" });
        decided.StatusCode.Should().Be(HttpStatusCode.OK, await decided.Content.ReadAsStringAsync());

        var completed = await WaitForSessionStatusAsync(admin, session.Id, "completed", TimeSpan.FromSeconds(30));
        var tool = completed.Messages.Single(message =>
            message.Role == "tool" && message.ToolName == "erp.requisition.draft");
        tool.Content.Should().Contain("ApprovalRejected");

        var requisitions = await GetAsync<List<RequisitionDto>>(admin, "/api/purchase-requisitions/all");
        requisitions!.Should().NotContain(entry => entry.Notes != null && entry.Notes.Contains(suffix));
    }

    [Fact]
    public async Task Cross_module_delivery_risk_task_drafts_the_announcement_after_approval()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var (admin, _) = await CreateAuthenticatedClientAsync("admin", AdminPassword, HostTenantName);
        var session = await PostAsync<AgentSessionDto>(admin, "/api/agent-sessions",
            new { title = $"交付风险 {suffix}" });
        var waiting = await PostAsync<AgentSessionDetailDto>(
            admin, $"/api/agent-sessions/{session.Id}/messages",
            new { content = $"分析订单交付风险 D-{suffix}" });
        waiting.Session.Status.Should().Be("waiting-approval");
        var approval = waiting.Approvals.Single(entry => entry.Status == "pending");
        approval.ToolName.Should().Be("oa.announcement.draft");
        waiting.Messages.Select(message => message.ToolName)
            .Should().Contain(["erp.crm.leads", "erp.mes.production-orders", "erp.stock.balances"]);

        var (approver, _) = await CreateAuthenticatedClientAsync(OaApproverName, OaApproverPassword, HostTenantName);
        var task = await FindAgentTaskAsync(approver, approval.ApprovalId);
        var decided = await approver.PostAsJsonAsync($"/api/approval-center/tasks/{task.HumanTaskId}/approve",
            new { comment = "公告内容已确认" });
        decided.StatusCode.Should().Be(HttpStatusCode.OK, await decided.Content.ReadAsStringAsync());

        var completed = await WaitForSessionStatusAsync(admin, session.Id, "completed", TimeSpan.FromSeconds(30));
        var tool = completed.Messages.Single(message =>
            message.Role == "tool" && message.ToolName == "oa.announcement.draft");
        tool.Content.Should().Contain("ANNOUNCEMENT_DRAFTED");
        using var toolJson = JsonDocument.Parse(tool.Content);
        var announcementId = toolJson.RootElement.GetProperty("output")
            .GetProperty("announcementId").GetString()!;

        var announcements = await GetAsync<List<AnnouncementDto>>(admin, "/api/oa-announcements");
        var draft = announcements!.Single(entry => entry.Id.ToString() == announcementId);
        draft.Title.Should().Be("交付风险提示（Copilot 起草）");
        draft.Content.Should().Contain("Copilot 交付风险巡检摘要");
    }

    [Fact]
    public async Task Proactive_scan_drafts_replenishment_requisitions_once()
    {
        var (admin, _) = await CreateAuthenticatedClientAsync("admin", AdminPassword, HostTenantName);
        await EnsureLowStockAsync(admin);
        await EnsureLowStockAsync(admin, "MAT-HOUSING-01");
        var first = await RunLowStockScanAsync();
        var second = await RunLowStockScanAsync();

        var requisitions = await GetAsync<List<RequisitionDto>>(admin, "/api/purchase-requisitions/all");
        var drafts = requisitions!
            .Where(entry => entry.TenantId == _factory.HostTenantId
                            && entry.Status == "Draft"
                            && entry.Notes != null
                            && entry.Notes.StartsWith("Copilot 低库存补货建议", StringComparison.Ordinal))
            .ToList();
        drafts.Should().NotBeEmpty("the seeded stock must contain low-stock materials");
        drafts.Select(entry => entry.Notes).Should().OnlyHaveUniqueItems();
        second.Should().Be(first, "a repeated scan must not duplicate the drafts");
    }

    [Fact]
    public async Task Replenishment_uses_total_stock_and_never_substitutes_another_item()
    {
        var (admin, _) = await CreateAuthenticatedClientAsync("admin", AdminPassword, HostTenantName);
        var materials = await GetAsync<List<MaterialDto>>(admin, "/api/material/all");
        var motor = materials!.Single(m => m.Code == "MAT-MOTOR-01");
        var locations = await GetAsync<List<StorageLocationDto>>(admin, "/api/storage-location/all");
        var bins = locations!.GroupBy(l => l.WarehouseId).First(group => group.Count() >= 2).Take(2).ToList();

        async Task CountAsync(decimal quantity)
        {
            var count = await PostAsync<StockCountDto>(admin, "/api/stock-counts", new
            {
                warehouseId = bins[0].WarehouseId,
                lines = bins.Select(bin => new { materialId = motor.Id, storageLocationId = bin.Id, countedQuantity = quantity })
            });
            var post = await admin.PostAsync($"/api/stock-counts/{count.Id}/post", null);
            post.StatusCode.Should().Be(HttpStatusCode.OK, await post.Content.ReadAsStringAsync());
        }

        async Task<AgentSessionDetailDto> RequestAsync(string code)
        {
            var session = await PostAsync<AgentSessionDto>(admin, "/api/agent-sessions", new { title = "补货核对" });
            return await PostAsync<AgentSessionDetailDto>(admin, $"/api/agent-sessions/{session.Id}/messages",
                new { content = $"起草补货请购 物料={code} 数量=6" });
        }

        await CountAsync(12m);
        var before = await GetAsync<JsonElement>(admin, "/api/dashboard/summary");
        (await RequestAsync(motor.Code)).Approvals.Should().BeEmpty();
        await CountAsync(4m);
        var after = await GetAsync<JsonElement>(admin, "/api/dashboard/summary");
        after.GetProperty("lowStockMaterialCount").GetInt32().Should()
            .Be(before.GetProperty("lowStockMaterialCount").GetInt32() + 1);
        (await RequestAsync("NO-SUCH-ITEM")).Approvals.Should().BeEmpty();
        var waiting = await RequestAsync(motor.Code);
        var approval = waiting.Approvals.Single(a => a.Status == "pending");
        var (approver, _) = await CreateAuthenticatedClientAsync(OaApproverName, OaApproverPassword, HostTenantName);
        var task = await FindAgentTaskAsync(approver, approval.ApprovalId);
        using var args = JsonDocument.Parse(task.ToolArguments);
        args.RootElement.GetProperty("materialCode").GetString().Should().Be(motor.Code);
        args.RootElement.GetProperty("quantity").GetDecimal().Should().Be(6m);
        args.RootElement.GetProperty("unitPrice").GetDecimal().Should().Be(0m);
    }

    private static async Task EnsureLowStockAsync(HttpClient admin, string code = "MAT-STEEL-01")
    {
        var materials = await GetAsync<List<MaterialDto>>(admin, "/api/material/all");
        var material = materials!.First(entry => entry.Code == code);
        var warehouses = await GetAsync<List<WarehouseDto>>(admin, "/api/warehouse/all");
        var locations = await GetAsync<List<StorageLocationDto>>(admin, "/api/storage-location/all");
        var location = locations!.First(entry => entry.WarehouseId == warehouses![0].Id);
        var count = await PostAsync<StockCountDto>(admin, "/api/stock-counts", new
        {
            warehouseId = warehouses![0].Id,
            notes = "P3.3 proactive scan fixture",
            lines = new[]
            {
                new { materialId = material.Id, storageLocationId = location.Id, countedQuantity = 1m }
            }
        });
        var post = await admin.PostAsync($"/api/stock-counts/{count.Id}/post", null);
        post.StatusCode.Should().Be(HttpStatusCode.OK, await post.Content.ReadAsStringAsync());
    }

    private async Task<int> RunLowStockScanAsync()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var job = scope.ServiceProvider.GetRequiredService<LowStockScanJob>();
        await job.ExecuteAsync(new JobExecutionContext<NoArgs>(
            new NoArgs(), new JobId(Guid.NewGuid()), null, null, null,
            DateTimeOffset.UtcNow, CancellationToken.None));
        var requisitions = scope.ServiceProvider.GetRequiredService<
            CrestCreates.Domain.Repositories.ICrestRepositoryBase<
                EnterpriseManagement.Domain.Entities.PurchaseRequisition, Guid>>();
        return requisitions.GetQueryable().Count(entry =>
            entry.Notes != null && entry.Notes.StartsWith("Copilot 低库存补货建议"));
    }

    private static async Task<ApprovalTaskDto> FindAgentTaskAsync(HttpClient approver, Guid approvalId)
    {
        var tasks = await GetAsync<List<ApprovalTaskDto>>(approver, "/api/approval-center/tasks");
        return tasks!.Single(entry => entry.AgentApprovalId == approvalId);
    }

    private static async Task<AgentSessionDetailDto> WaitForSessionStatusAsync(
        HttpClient client, Guid sessionId, string status, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        AgentSessionDetailDto? detail = null;
        while (DateTime.UtcNow < deadline)
        {
            detail = await GetAsync<AgentSessionDetailDto>(client, $"/api/agent-sessions/{sessionId}");
            if (detail!.Session.Status == status)
            {
                return detail;
            }

            if (detail.Session.Status is "failed" or "cancelled")
            {
                throw new Xunit.Sdk.XunitException(
                    $"The suspended run must end as '{status}', but it ended as " +
                    $"'{detail.Session.Status}'.");
            }

            await Task.Delay(250);
        }

        throw new Xunit.Sdk.XunitException(
            $"Session {sessionId} did not reach '{status}' within {timeout.TotalSeconds:0}s " +
            $"(last: '{detail?.Session.Status}').");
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

    private async Task CreateUserAsync(HttpClient admin, string userName, string tenantId)
    {
        var response = await admin.PostAsJsonAsync("/api/users", new
        {
            userName,
            email = $"{userName}@example.test",
            password = "CopilotRequester123!",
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

    private static async Task<T> PostAsync<T>(HttpClient client, string route, object? body = null)
    {
        var response = body is null
            ? await client.PostAsync(route, null)
            : await client.PostAsJsonAsync(route, body);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await ReadAsync<CrestCreates.DynamicApi.DynamicApiResponse<T>>(response))!.Data!;
    }

    private static async Task<T?> GetAsync<T>(HttpClient client, string route)
    {
        var response = await client.GetAsync(route);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await ReadAsync<CrestCreates.DynamicApi.DynamicApiResponse<T>>(response))!.Data;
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
        public string Status { get; set; } = string.Empty;
    }

    private sealed class AgentMessageDto
    {
        public string Role { get; set; } = string.Empty;
        public string Content { get; set; } = string.Empty;
        public string? ToolName { get; set; }
    }

    private sealed class AgentApprovalDto
    {
        public Guid ApprovalId { get; set; }
        public string ToolName { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
    }

    private sealed class AgentRunDto
    {
        public string Status { get; set; } = string.Empty;
    }

    private sealed class AgentSessionDetailDto
    {
        public AgentSessionDto Session { get; set; } = new();
        public List<AgentMessageDto> Messages { get; set; } = [];
        public AgentRunDto? Run { get; set; }
        public List<AgentApprovalDto> Approvals { get; set; } = [];
    }

    private sealed class ApprovalTaskDto
    {
        public string HumanTaskId { get; set; } = string.Empty;
        public string TaskType { get; set; } = string.Empty;
        public Guid AgentApprovalId { get; set; }
        public string ToolArguments { get; set; } = string.Empty;
        public string RequesterId { get; set; } = string.Empty;
    }

    private sealed class RequisitionDto
    {
        public Guid Id { get; set; }
        public string Number { get; set; } = string.Empty;
        public string RequesterId { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public string? Notes { get; set; }
        public Guid TenantId { get; set; }
    }

    private sealed class MaterialDto
    {
        public Guid Id { get; set; }
        public string Code { get; set; } = string.Empty;
    }

    private sealed class WarehouseDto
    {
        public Guid Id { get; set; }
    }

    private sealed class StorageLocationDto
    {
        public Guid Id { get; set; }
        public Guid WarehouseId { get; set; }
    }

    private sealed class StockCountDto
    {
        public Guid Id { get; set; }
    }

    private sealed class AnnouncementDto
    {
        public Guid Id { get; set; }
        public string Title { get; set; } = string.Empty;
        public string Content { get; set; } = string.Empty;
    }

    private sealed class AuditPageDto
    {
        public List<AuditLogDto> Items { get; set; } = [];
        public int TotalCount { get; set; }
    }

    private sealed class AuditLogDto
    {
        public string? ServiceName { get; set; }
        public string? MethodName { get; set; }
        public string? Url { get; set; }
    }
}
