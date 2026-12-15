using System.Collections.Immutable;
using CrestCreates.Agent.Orchestration;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.Domain.Shared.Attributes;
using CrestCreates.Domain.Shared.Exceptions;
using CrestCreates.MultiTenancy.Abstract;
using CrestCreates.Platform.Agent.Contracts;
using CrestCreates.Platform.Agent.Runtime;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CrestCreates.Platform.Agent.Services;

[CrestService]
public sealed class AgentChatAppService(
    IAgentChatStore store,
    IAgentExecutionStore executions,
    AgentRunCoordinator coordinator,
    IAgentChatTurnDriver runner,
    IAgentChatMemory memory,
    AgentChatEventHub events,
    IPermissionChecker permissions,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    IOptions<AgentChatRuntimeOptions> optionsAccessor,
    TimeProvider clock,
    ILogger<AgentChatAppService> logger) : IAgentChatAppService
{
    private const int MemoryContextLength = 2000;

    private AgentChatRuntimeOptions Options => optionsAccessor.Value;

    public async Task<AgentChatSessionDto> CreateSessionAsync(
        CreateAgentChatSessionInput input, CancellationToken cancellationToken = default)
    {
        await permissions.CheckAsync(AgentChatPermissions.SessionCreate);
        var tenantId = RequireTenantId();
        var ownerId = RequireUserId();
        var now = clock.GetUtcNow();
        var title = string.IsNullOrWhiteSpace(input?.Title) ? "新会话" : input.Title.Trim();
        var session = new AgentChatSessionRecord(
            Guid.NewGuid(), tenantId, ownerId, Options.AgentId,
            title.Length <= 100 ? title : title[..100],
            AgentChatSessionStatus.Active, null, now, now);
        await store.CreateSessionAsync(session, cancellationToken);
        return AgentChatMapper.ToDto(session, 0);
    }

    public async Task<IReadOnlyList<AgentChatSessionDto>> GetSessionsAsync(
        CancellationToken cancellationToken = default)
    {
        await permissions.CheckAsync(AgentChatPermissions.SessionSearch);
        var tenantId = RequireTenantId();
        var ownerId = RequireUserId();
        var sessions = await store.ListSessionsAsync(tenantId, ownerId, cancellationToken);
        var result = new List<AgentChatSessionDto>(sessions.Count);
        foreach (var session in sessions)
        {
            var messages = await store.ListMessagesAsync(session.Id, cancellationToken);
            result.Add(AgentChatMapper.ToDto(session, messages.Count));
        }

        return result;
    }

    public async Task<AgentChatSessionDetailDto> GetSessionAsync(
        Guid sessionId, CancellationToken cancellationToken = default)
    {
        await permissions.CheckAsync(AgentChatPermissions.SessionSearch);
        var tenantId = RequireTenantId();
        var ownerId = RequireUserId();
        await LoadOwnedSessionAsync(sessionId, tenantId, ownerId, cancellationToken);
        return await BuildDetailAsync(sessionId, cancellationToken);
    }

    public async Task<AgentChatSessionDetailDto> SendMessageAsync(
        Guid sessionId, SendAgentChatMessageInput input, CancellationToken cancellationToken = default)
    {
        await permissions.CheckAsync(AgentChatPermissions.SessionUse);
        var tenantId = RequireTenantId();
        var ownerId = RequireUserId();
        var content = input?.Content?.Trim() ?? string.Empty;
        if (content.Length == 0)
        {
            throw new ArgumentException("消息内容不能为空。", nameof(input));
        }

        if (content.Length > Options.MaxMessageLength)
        {
            throw new ArgumentException($"消息长度不能超过 {Options.MaxMessageLength} 个字符。", nameof(input));
        }

        var session = await LoadOwnedSessionAsync(sessionId, tenantId, ownerId, cancellationToken);
        if (session.Status is AgentChatSessionStatus.Running or AgentChatSessionStatus.WaitingApproval)
        {
            throw new InvalidOperationException("会话正在执行或等待审批，无法发送新消息。");
        }

        var now = clock.GetUtcNow();
        var runId = Guid.NewGuid();
        var message = new AgentChatMessageRecord(
            Guid.NewGuid(), session.Id, tenantId, AgentChatMessageRole.User, content, runId, null, now);
        await store.AppendMessageAsync(message, cancellationToken);
        AgentChatEvents.PublishMessage(events, session.Id, AgentChatMapper.ToDto(message), clock);
        await AppendMemoryContextAsync(session, content, runId, cancellationToken);

        var assignment = new AgentRunAssignment(
            runId,
            session.AgentId,
            content,
            new AgentBudget(Options.ModelTokenBudget, Options.ToolCallBudget),
            [.. Options.Tools.Where(tool => !string.IsNullOrWhiteSpace(tool)).Distinct(StringComparer.Ordinal)],
            ImmutableArray<AgentArtifactReference>.Empty);
        var owner = await coordinator.StartAsync(
            new AgentExecutionKey(tenantId, runId), ownerId, now + Options.RunTimeout, assignment, cancellationToken);

        var running = session with { Status = AgentChatSessionStatus.Running, CurrentRunId = runId, UpdatedAt = now };
        await store.UpdateSessionAsync(running, cancellationToken);
        var runDto = AgentChatMapper.ToDto(
            await coordinator.ReadRunAsync(new AgentExecutionKey(tenantId, runId), owner, cancellationToken));
        AgentChatEvents.PublishRun(events, session.Id, AgentChatEventTypes.RunStarted, runDto, clock);
        AgentChatEvents.PublishSession(events, session.Id,
            AgentChatMapper.ToDto(running, (await store.ListMessagesAsync(session.Id, cancellationToken)).Count),
            clock);

        await DriveSafelyAsync(running, owner, cancellationToken);
        return await BuildDetailAsync(sessionId, cancellationToken);
    }

    public async Task<AgentChatSessionDetailDto> CancelRunAsync(
        Guid sessionId, CancellationToken cancellationToken = default)
    {
        await permissions.CheckAsync(AgentChatPermissions.SessionUse);
        var tenantId = RequireTenantId();
        var ownerId = RequireUserId();
        var session = await LoadOwnedSessionAsync(sessionId, tenantId, ownerId, cancellationToken);
        if (session.CurrentRunId is not Guid runId ||
            session.Status is not (AgentChatSessionStatus.Running or AgentChatSessionStatus.WaitingApproval))
        {
            return await BuildDetailAsync(sessionId, cancellationToken);
        }

        var key = new AgentExecutionKey(tenantId, runId);
        var execution = await executions.FindAsync(key, cancellationToken);
        if (execution is not null && execution.Runs.TryGetValue(runId, out var run) && run.Result is null)
        {
            await coordinator.FinishAsync(key, run.Owner, new AgentRunResult(AgentResultKind.Cancelled, "CancelledByUser"),
                cancellationToken);
        }

        var now = clock.GetUtcNow();
        var approvals = await store.ListApprovalsAsync(session.Id, cancellationToken);
        foreach (var approval in approvals.Where(candidate =>
                     candidate.RunId == runId && candidate.Status == AgentChatApprovalStatus.Pending))
        {
            var cancelledApproval = approval with
            {
                Status = AgentChatApprovalStatus.Cancelled,
                DecidedAt = now,
                Comment = "运行已取消"
            };
            await store.SaveApprovalAsync(cancelledApproval, cancellationToken);
            AgentChatEvents.PublishApproval(events, session.Id, AgentChatEventTypes.ApprovalDecided,
                AgentChatMapper.ToDto(cancelledApproval), clock);
        }

        var latest = await store.GetSessionAsync(session.Id, cancellationToken) ?? session;
        var cancelled = latest with { Status = AgentChatSessionStatus.Cancelled, UpdatedAt = now };
        await store.UpdateSessionAsync(cancelled, cancellationToken);
        if (execution is not null && execution.Runs.TryGetValue(runId, out var finalRun))
        {
            AgentChatEvents.PublishRun(events, session.Id, AgentChatEventTypes.RunCancelled,
                AgentChatMapper.ToDto(finalRun), clock);
        }

        AgentChatEvents.PublishSession(events, session.Id,
            AgentChatMapper.ToDto(cancelled, (await store.ListMessagesAsync(session.Id, cancellationToken)).Count),
            clock);
        return await BuildDetailAsync(sessionId, cancellationToken);
    }

    private async Task AppendMemoryContextAsync(
        AgentChatSessionRecord session, string task, Guid runId, CancellationToken cancellationToken)
    {
        IReadOnlyList<string> recalled;
        try
        {
            recalled = await memory.RecallAsync(session, task, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Agent memory recall failed for session {SessionId}.", session.Id);
            return;
        }

        var lines = recalled.Where(line => !string.IsNullOrWhiteSpace(line)).ToArray();
        if (lines.Length == 0)
        {
            return;
        }

        var content = string.Join('\n', lines.Select(line => $"- {line.Trim()}"));
        if (content.Length > MemoryContextLength)
        {
            content = content[..MemoryContextLength];
        }

        var message = new AgentChatMessageRecord(
            Guid.NewGuid(), session.Id, session.TenantId, AgentChatMessageRole.System,
            $"会话记忆（Agent.Memory）：\n{content}", runId, null, clock.GetUtcNow());
        await store.AppendMessageAsync(message, cancellationToken);
        AgentChatEvents.PublishMessage(events, session.Id, AgentChatMapper.ToDto(message), clock);
    }

    private async Task DriveSafelyAsync(
        AgentChatSessionRecord session, AgentRunOwner owner, CancellationToken cancellationToken)
    {
        try
        {
            await runner.DriveAsync(session, owner, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Agent chat run {RunId} failed in the turn driver.", owner.RunId);
            await TryMarkRunFailedAsync(session, owner, CancellationToken.None);
        }
    }

    private async Task TryMarkRunFailedAsync(
        AgentChatSessionRecord session, AgentRunOwner owner, CancellationToken cancellationToken)
    {
        try
        {
            var key = new AgentExecutionKey(session.TenantId, owner.RunId);
            var execution = await executions.FindAsync(key, cancellationToken);
            if (execution is not null && execution.Runs.TryGetValue(owner.RunId, out var run) &&
                run.Result is null && run.Wait is null)
            {
                await coordinator.FinishAsync(key, run.Owner,
                    new AgentRunResult(AgentResultKind.Failed, "RunnerFailure"), cancellationToken);
            }

            var latest = await store.GetSessionAsync(session.Id, cancellationToken);
            if (latest is not null && latest.Status is AgentChatSessionStatus.Running)
            {
                var failed = latest with { Status = AgentChatSessionStatus.Failed, UpdatedAt = clock.GetUtcNow() };
                await store.UpdateSessionAsync(failed, cancellationToken);
                AgentChatEvents.PublishSession(events, session.Id,
                    AgentChatMapper.ToDto(failed, (await store.ListMessagesAsync(session.Id, cancellationToken)).Count),
                    clock);
            }
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Agent chat run {RunId} failure recovery did not complete.", owner.RunId);
        }
    }

    private async Task<AgentChatSessionRecord> LoadOwnedSessionAsync(
        Guid sessionId, string tenantId, string ownerId, CancellationToken cancellationToken)
    {
        var session = await store.GetSessionAsync(sessionId, cancellationToken);
        if (session is null ||
            !string.Equals(session.TenantId, tenantId, StringComparison.Ordinal) ||
            !string.Equals(session.OwnerId, ownerId, StringComparison.Ordinal))
        {
            throw new CrestEntityNotFoundException("AgentChatSession", sessionId);
        }

        return session;
    }

    private async Task<AgentChatSessionDetailDto> BuildDetailAsync(
        Guid sessionId, CancellationToken cancellationToken)
    {
        var session = await store.GetSessionAsync(sessionId, cancellationToken)
                      ?? throw new CrestEntityNotFoundException("AgentChatSession", sessionId);
        var messages = await store.ListMessagesAsync(sessionId, cancellationToken);
        var approvals = await store.ListApprovalsAsync(sessionId, cancellationToken);
        AgentChatRunDto? run = null;
        if (session.CurrentRunId is Guid runId)
        {
            var execution = await executions.FindAsync(
                new AgentExecutionKey(session.TenantId, runId), cancellationToken);
            if (execution is not null && execution.Runs.TryGetValue(runId, out var snapshot))
            {
                run = AgentChatMapper.ToDto(snapshot);
            }
        }

        return new AgentChatSessionDetailDto
        {
            Session = AgentChatMapper.ToDto(session, messages.Count),
            Messages = messages.Select(AgentChatMapper.ToDto).ToList(),
            Run = run,
            Approvals = approvals.Select(AgentChatMapper.ToDto).ToList()
        };
    }

    private string RequireTenantId()
    {
        var tenantId = currentTenant.Id;
        if (string.IsNullOrWhiteSpace(tenantId))
        {
            throw new InvalidOperationException("Agent chat requires a tenant context.");
        }

        return tenantId;
    }

    private string RequireUserId()
    {
        if (!currentUser.IsAuthenticated || string.IsNullOrWhiteSpace(currentUser.Id))
        {
            throw new UnauthorizedAccessException("An authenticated user is required for agent chat.");
        }

        return currentUser.Id;
    }
}
