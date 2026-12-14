using System.Collections.Immutable;
using System.Text.Json;
using CrestCreates.Agent.Orchestration;

namespace CrestCreates.Platform.Agent.Runtime;

public enum AgentChatSessionStatus
{
    Active = 0,
    Running = 1,
    WaitingApproval = 2,
    Completed = 3,
    Failed = 4,
    Cancelled = 5
}

public enum AgentChatMessageRole
{
    User = 0,
    Assistant = 1,
    Tool = 2,
    System = 3
}

public enum AgentChatApprovalStatus
{
    Pending = 0,
    Approved = 1,
    Rejected = 2,
    Cancelled = 3
}

public sealed record AgentChatSessionRecord(
    Guid Id,
    string TenantId,
    string OwnerId,
    string AgentId,
    string Title,
    AgentChatSessionStatus Status,
    Guid? CurrentRunId,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record AgentChatMessageRecord(
    Guid Id,
    Guid SessionId,
    string TenantId,
    AgentChatMessageRole Role,
    string Content,
    Guid? RunId,
    string? ToolName,
    DateTimeOffset CreatedAt);

public sealed record AgentChatApprovalRecord(
    Guid Id,
    Guid SessionId,
    Guid RunId,
    string TenantId,
    string RequesterId,
    int Round,
    string ToolName,
    JsonElement? Arguments,
    string Title,
    string Summary,
    Guid WaitId,
    AgentChatApprovalStatus Status,
    string? DecidedBy,
    string? Comment,
    DateTimeOffset CreatedAt,
    DateTimeOffset? DecidedAt)
{
    public AgentChatApprovalRecord Snapshot() => this with { Arguments = Arguments?.Clone() };
}

public interface IAgentChatStore
{
    ValueTask<AgentChatSessionRecord> CreateSessionAsync(
        AgentChatSessionRecord session, CancellationToken cancellationToken = default);

    ValueTask<AgentChatSessionRecord?> GetSessionAsync(Guid sessionId, CancellationToken cancellationToken = default);

    ValueTask<IReadOnlyList<AgentChatSessionRecord>> ListSessionsAsync(
        string tenantId, string ownerId, CancellationToken cancellationToken = default);

    ValueTask UpdateSessionAsync(AgentChatSessionRecord session, CancellationToken cancellationToken = default);

    ValueTask<AgentChatMessageRecord> AppendMessageAsync(
        AgentChatMessageRecord message, CancellationToken cancellationToken = default);

    ValueTask<IReadOnlyList<AgentChatMessageRecord>> ListMessagesAsync(
        Guid sessionId, CancellationToken cancellationToken = default);

    ValueTask SaveApprovalAsync(AgentChatApprovalRecord approval, CancellationToken cancellationToken = default);

    ValueTask<AgentChatApprovalRecord?> GetApprovalAsync(
        Guid approvalId, CancellationToken cancellationToken = default);

    ValueTask<IReadOnlyList<AgentChatApprovalRecord>> ListApprovalsAsync(
        Guid sessionId, CancellationToken cancellationToken = default);

    ValueTask<IReadOnlyList<AgentChatApprovalRecord>> ListPendingApprovalsAsync(
        string tenantId, CancellationToken cancellationToken = default);

    ValueTask<AgentChatApprovalRecord?> FindApprovalAsync(
        Guid runId, int round, CancellationToken cancellationToken = default);
}

/// <summary>
/// Process-local session/message/approval store. Hosts persist runs through
/// <see cref="IAgentExecutionStore"/>; chat history durability is a host choice by replacing
/// this registration. Restart loses chat history and pending approval records — a recorded
/// boundary of the minimal runtime.
/// </summary>
public sealed class InMemoryAgentChatStore : IAgentChatStore
{
    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, AgentChatSessionRecord> _sessions = [];
    private readonly Dictionary<Guid, List<AgentChatMessageRecord>> _messages = [];
    private readonly Dictionary<Guid, AgentChatApprovalRecord> _approvals = [];

    public ValueTask<AgentChatSessionRecord> CreateSessionAsync(
        AgentChatSessionRecord session, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(session);
        lock (_gate)
        {
            if (!_sessions.TryAdd(session.Id, session))
                throw new InvalidOperationException("The agent chat session already exists.");
            _messages[session.Id] = [];
        }

        return ValueTask.FromResult(session);
    }

    public ValueTask<AgentChatSessionRecord?> GetSessionAsync(
        Guid sessionId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            return ValueTask.FromResult(_sessions.GetValueOrDefault(sessionId));
        }
    }

    public ValueTask<IReadOnlyList<AgentChatSessionRecord>> ListSessionsAsync(
        string tenantId, string ownerId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            IReadOnlyList<AgentChatSessionRecord> result = _sessions.Values
                .Where(session => string.Equals(session.TenantId, tenantId, StringComparison.Ordinal)
                                  && string.Equals(session.OwnerId, ownerId, StringComparison.Ordinal))
                .OrderByDescending(session => session.UpdatedAt)
                .ToArray();
            return ValueTask.FromResult(result);
        }
    }

    public ValueTask UpdateSessionAsync(
        AgentChatSessionRecord session, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(session);
        lock (_gate)
        {
            if (!_sessions.ContainsKey(session.Id))
                throw new InvalidOperationException("The agent chat session does not exist.");
            _sessions[session.Id] = session;
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask<AgentChatMessageRecord> AppendMessageAsync(
        AgentChatMessageRecord message, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(message);
        lock (_gate)
        {
            if (!_messages.TryGetValue(message.SessionId, out var messages))
                throw new InvalidOperationException("The agent chat session does not exist.");
            messages.Add(message);
        }

        return ValueTask.FromResult(message);
    }

    public ValueTask<IReadOnlyList<AgentChatMessageRecord>> ListMessagesAsync(
        Guid sessionId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            IReadOnlyList<AgentChatMessageRecord> result =
                _messages.TryGetValue(sessionId, out var messages) ? messages.ToArray() : [];
            return ValueTask.FromResult(result);
        }
    }

    public ValueTask SaveApprovalAsync(
        AgentChatApprovalRecord approval, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(approval);
        lock (_gate)
        {
            _approvals[approval.Id] = approval.Snapshot();
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask<AgentChatApprovalRecord?> GetApprovalAsync(
        Guid approvalId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            return ValueTask.FromResult(
                _approvals.TryGetValue(approvalId, out var approval) ? approval.Snapshot() : null);
        }
    }

    public ValueTask<IReadOnlyList<AgentChatApprovalRecord>> ListApprovalsAsync(
        Guid sessionId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            IReadOnlyList<AgentChatApprovalRecord> result = _approvals.Values
                .Where(approval => approval.SessionId == sessionId)
                .OrderBy(approval => approval.CreatedAt)
                .Select(approval => approval.Snapshot())
                .ToArray();
            return ValueTask.FromResult(result);
        }
    }

    public ValueTask<IReadOnlyList<AgentChatApprovalRecord>> ListPendingApprovalsAsync(
        string tenantId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            IReadOnlyList<AgentChatApprovalRecord> result = _approvals.Values
                .Where(approval => approval.Status == AgentChatApprovalStatus.Pending
                                   && string.Equals(approval.TenantId, tenantId, StringComparison.Ordinal))
                .OrderBy(approval => approval.CreatedAt)
                .Select(approval => approval.Snapshot())
                .ToArray();
            return ValueTask.FromResult(result);
        }
    }

    public ValueTask<AgentChatApprovalRecord?> FindApprovalAsync(
        Guid runId, int round, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            var approval = _approvals.Values
                .Where(candidate => candidate.RunId == runId && candidate.Round == round)
                .OrderByDescending(candidate => candidate.CreatedAt)
                .FirstOrDefault();
            return ValueTask.FromResult(approval?.Snapshot());
        }
    }
}
