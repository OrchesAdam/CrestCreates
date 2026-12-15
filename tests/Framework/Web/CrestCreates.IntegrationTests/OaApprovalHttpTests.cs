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
/// P2.3 acceptance: the OA closure runs on the shared PalORM business schema — announcement
/// lifecycle, leave/expense submit → generic HumanTask approval (candidate role oa-approver) →
/// outbox write-back, plus fail-closed guards (self-approval, repeated submit, published edit).
/// </summary>
public class OaApprovalHttpTests : IClassFixture<EnterpriseManagementWebApplicationFactory>
{
    private const string HostTenantName = "host";
    private const string AdminPassword = "Admin123!";
    private const string UserPassword = "OaUser123!";
    private const string OaApproverUser = "oa-approver";
    private const string OaApproverPassword = "OaApprover#2026";

    private static readonly string[] EmployeePermissions =
    [
        "OaLeaveRequest.Create",
        "OaLeaveRequest.Get",
        "OaLeaveRequest.Search",
        "OaLeaveRequest.Submit",
        "OaExpenseClaim.Create",
        "OaExpenseClaim.Get",
        "OaExpenseClaim.Search",
        "OaExpenseClaim.Submit"
    ];

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly EnterpriseManagementWebApplicationFactory _factory;

    public OaApprovalHttpTests(EnterpriseManagementWebApplicationFactory factory)
    {
        _factory = factory;
        _factory.EnsureSeedCompleteAsync().GetAwaiter().GetResult();
    }

    [Fact]
    public async Task Announcement_lifecycle_and_permission_guard()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var (admin, _) = await CreateAuthenticatedClientAsync("admin", AdminPassword, HostTenantName);
        var hostTenantId = await GetTenantIdAsync(admin);

        var title = $"P2.3 公告 {suffix}";
        var created = await PostAsync<OaAnnouncementDto>(admin, "/api/oa-announcements", new
        {
            title,
            content = "P2.3 公告生命周期验收内容。"
        });
        created.Status.Should().Be(OaAnnouncementStatus.Draft);

        var published = await PostAsync<OaAnnouncementDto>(admin, $"/api/oa-announcements/{created.Id}/publish");
        published.Status.Should().Be(OaAnnouncementStatus.Published);
        published.PublishedAt.Should().NotBeNull();

        (await admin.PutAsJsonAsync($"/api/oa-announcements/{created.Id}", new { title, content = "修改已发布公告" }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest, "published announcements are not editable");
        (await admin.DeleteAsync($"/api/oa-announcements/{created.Id}")).StatusCode.Should()
            .Be(HttpStatusCode.BadRequest, "published announcements must be withdrawn before deletion");

        var withdrawn = await PostAsync<OaAnnouncementDto>(admin, $"/api/oa-announcements/{created.Id}/withdraw");
        withdrawn.Status.Should().Be(OaAnnouncementStatus.Withdrawn);
        (await admin.PostAsync($"/api/oa-announcements/{created.Id}/publish", null)).StatusCode.Should()
            .Be(HttpStatusCode.BadRequest, "a withdrawn announcement cannot be republished");

        var list = await GetAsync<DynamicApiResponse<List<OaAnnouncementDto>>>(admin, "/api/oa-announcements");
        list!.Data!.Should().Contain(entry => entry.Title == title);
        list.Data!.Should().Contain(entry => entry.Title == "关于 2026 年度盘点安排的通知" && entry.Status == OaAnnouncementStatus.Published);

        (await admin.DeleteAsync($"/api/oa-announcements/{created.Id}")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await admin.GetAsync($"/api/oa-announcements/{created.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // A user without OA announcement permissions is fail-closed.
        var userName = $"oa-outsider-{suffix}";
        await CreateUserAsync(admin, userName, hostTenantId);
        var (outsider, _) = await CreateAuthenticatedClientAsync(userName, UserPassword, hostTenantId);
        (await outsider.GetAsync("/api/oa-announcements")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Leave_submit_and_approval_write_back()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var (admin, _) = await CreateAuthenticatedClientAsync("admin", AdminPassword, HostTenantName);
        var hostTenantId = await GetTenantIdAsync(admin);

        var employeeName = $"oa-employee-lv-{suffix}";
        var employeeSubject = await CreateUserAsync(admin, employeeName, hostTenantId);
        await GrantPermissionsAsync(admin, employeeSubject, hostTenantId, EmployeePermissions);

        var (employee, _) = await CreateAuthenticatedClientAsync(employeeName, UserPassword, hostTenantId);
        var leave = await PostAsync<OaLeaveRequestDto>(employee, "/api/oa-leave-requests", new
        {
            leaveType = "Annual",
            startDate = DateTime.UtcNow.AddDays(3),
            endDate = DateTime.UtcNow.AddDays(4),
            days = 2m,
            reason = "P2.3 年假验收"
        });
        leave.Status.Should().Be(OaRequestStatus.Draft);

        var submitted = await PostAsync<OaLeaveRequestDto>(employee, $"/api/oa-leave-requests/{leave.Id}/submit");
        submitted.Status.Should().Be(OaRequestStatus.PendingApproval);
        (await employee.PostAsync($"/api/oa-leave-requests/{leave.Id}/submit", null)).StatusCode.Should()
            .Be(HttpStatusCode.BadRequest, "a submitted leave cannot be submitted twice");

        var (approver, _) = await CreateAuthenticatedClientAsync(OaApproverUser, OaApproverPassword, hostTenantId);
        var approverSubject = await GetSubjectIdAsync(approver);
        var tasks = await GetAsync<DynamicApiResponse<List<ApprovalTaskDto>>>(approver, "/api/approval-center/tasks");
        var task = tasks!.Data!.Single(entry => entry.TaskType == "leave" && entry.DocumentTitle.Contains("年假"));
        Guid.Parse(task.RequesterId).Should().Be(Guid.Parse(employeeSubject));
        task.Amount.Should().Be(2m);

        var decision = await PostAsync<ApprovalTaskDto>(
            approver, $"/api/approval-center/tasks/{task.HumanTaskId}/approve", new { comment = "同意，注意交接" });
        decision.TaskType.Should().Be("leave");

        var approved = await WaitForAsync(
            () => GetAsync<DynamicApiResponse<OaLeaveRequestDto>>(employee, $"/api/oa-leave-requests/{leave.Id}"),
            dto => dto!.Data!.Status != OaRequestStatus.PendingApproval,
            TimeSpan.FromSeconds(30));
        approved!.Data!.Status.Should().Be(OaRequestStatus.Approved);
        Guid.Parse(approved.Data!.ApproverId!).Should().Be(Guid.Parse(approverSubject));
        approved.Data!.DecisionComment.Should().Be("同意，注意交接");

        (await approver.PostAsJsonAsync(
                $"/api/approval-center/tasks/{task.HumanTaskId}/approve", new { comment = "再次批准" }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest, "the task is no longer pending");
    }

    [Fact]
    public async Task Expense_rejection_routing_and_self_approval_guard()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var (admin, _) = await CreateAuthenticatedClientAsync("admin", AdminPassword, HostTenantName);
        var hostTenantId = await GetTenantIdAsync(admin);

        var employeeName = $"oa-employee-ex-{suffix}";
        var employeeSubject = await CreateUserAsync(admin, employeeName, hostTenantId);
        await GrantPermissionsAsync(admin, employeeSubject, hostTenantId, EmployeePermissions);
        var (employee, _) = await CreateAuthenticatedClientAsync(employeeName, UserPassword, hostTenantId);

        var claim = await PostAsync<OaExpenseClaimDto>(employee, "/api/oa-expenses", new
        {
            title = $"P2.3 差旅报销 {suffix}",
            amount = 3560.50m,
            notes = "高铁与住宿"
        });
        claim.Status.Should().Be(OaRequestStatus.Draft);
        (await employee.PostAsync($"/api/oa-expenses/{claim.Id}/submit", null)).StatusCode.Should().Be(HttpStatusCode.OK);

        var (approver, _) = await CreateAuthenticatedClientAsync(OaApproverUser, OaApproverPassword, hostTenantId);
        var approverSubject = await GetSubjectIdAsync(approver);
        var tasks = await GetAsync<DynamicApiResponse<List<ApprovalTaskDto>>>(approver, "/api/approval-center/tasks");
        var task = tasks!.Data!.Single(entry => entry.TaskType == "expense" && entry.DocumentTitle.Contains(suffix));
        task.Amount.Should().Be(3560.50m);

        await PostAsync<ApprovalTaskDto>(
            approver, $"/api/approval-center/tasks/{task.HumanTaskId}/reject", new { comment = "发票不齐，请补充" });

        var rejected = await WaitForAsync(
            () => GetAsync<DynamicApiResponse<OaExpenseClaimDto>>(employee, $"/api/oa-expenses/{claim.Id}"),
            dto => dto!.Data!.Status != OaRequestStatus.PendingApproval,
            TimeSpan.FromSeconds(30));
        rejected!.Data!.Status.Should().Be(OaRequestStatus.Rejected);
        rejected.Data!.DecisionComment.Should().Be("发票不齐，请补充");

        // Self-approval is fail-closed even for the approver role: the OA approver submits their
        // own claim and may not decide it.
        await GrantPermissionsAsync(admin, approverSubject, hostTenantId,
            ["OaExpenseClaim.Create", "OaExpenseClaim.Get", "OaExpenseClaim.Search", "OaExpenseClaim.Submit"]);
        var own = await PostAsync<OaExpenseClaimDto>(approver, "/api/oa-expenses", new
        {
            title = $"P2.3 自批报销 {suffix}",
            amount = 88m
        });
        (await approver.PostAsync($"/api/oa-expenses/{own.Id}/submit", null)).StatusCode.Should().Be(HttpStatusCode.OK);

        var ownTasks = await GetAsync<DynamicApiResponse<List<ApprovalTaskDto>>>(approver, "/api/approval-center/tasks");
        var ownTask = ownTasks!.Data!.Single(entry => entry.TaskType == "expense" && entry.DocumentTitle.Contains("自批报销"));
        (await approver.PostAsJsonAsync(
                $"/api/approval-center/tasks/{ownTask.HumanTaskId}/approve", new { comment = "自己批准自己" }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden, "the requester cannot approve their own document");

        // A user without the approver role cannot decide OA tasks either.
        (await employee.PostAsJsonAsync(
                $"/api/approval-center/tasks/{ownTask.HumanTaskId}/approve", new { comment = "越权审批" }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    private async Task<string> CreateUserAsync(HttpClient admin, string userName, string tenantId)
    {
        var createUser = await admin.PostAsJsonAsync("/api/users", new
        {
            userName,
            email = $"{userName}@example.test",
            password = UserPassword,
            tenantId
        });
        createUser.StatusCode.Should().Be(HttpStatusCode.OK, await createUser.Content.ReadAsStringAsync());
        var created = await ReadAsync<DynamicApiResponse<UserProjection>>(createUser);
        return created!.Data!.Id.ToString();
    }

    private async Task GrantPermissionsAsync(
        HttpClient admin, string subjectId, string tenantId, IEnumerable<string> permissions)
    {
        foreach (var permission in permissions)
        {
            var grant = await admin.PostAsJsonAsync(
                $"/api/permission-grants/user/{subjectId}",
                new { permissionName = permission, scope = "Tenant", tenantId });
            grant.StatusCode.Should().Be(HttpStatusCode.OK, await grant.Content.ReadAsStringAsync());
        }
    }

    private static async Task<T> WaitForAsync<T>(
        Func<Task<T>> fetch, Func<T, bool> predicate, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            var value = await fetch();
            if (predicate(value))
            {
                return value;
            }
            await Task.Delay(500);
        }
        throw new TimeoutException($"Condition was not satisfied within {timeout}.");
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

    private sealed class UserProjection
    {
        public Guid Id { get; set; }
        public string UserName { get; set; } = string.Empty;
    }
}
