using System.Security.Cryptography;
using System.Text;
using CrestCreates.Agent.Orchestration;
using CrestCreates.Authorization.Abstractions;
using Microsoft.Extensions.Logging;

namespace CrestCreates.Platform.Agent.Runtime;

public interface IAgentChatApprovalService
{
    /// <summary>
    /// Single decision path for agent tool approvals. HTTP decisions and host-side obligations
    /// (for example a HumanTask completion consumer) both call this method; identity,
    /// self-approval, idempotency and resume guards live in one implementation.
    /// </summary>
    Task<AgentChatApprovalRecord> DecideAsync(
        Guid approvalId, string tenantId, string deciderId, bool approved, string? comment,
        CancellationToken cancellationToken = default);
}

internal sealed class AgentChatApprovalCoordinator(
    IAgentChatStore store,
    IAgentExecutionStore executions,
    AgentRunCoordinator coordinator,
    IAgentChatApprovalObserver observer,
    IAgentChatTurnDriver runner,
    AgentChatEventHub events,
    TimeProvider clock,
    ILogger<AgentChatApprovalCoordinator> logger) : IAgentChatApprovalService
{
    public async Task<AgentChatApprovalRecord> DecideAsync(
        Guid approvalId,
        string tenantId,
        string deciderId,
        bool approved,
        string? comment,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
        ArgumentException.ThrowIfNullOrWhiteSpace(deciderId);
        var approval = await store.GetApprovalAsync(approvalId, cancellationToken)
                       ?? throw new InvalidOperationException("The agent approval does not exist.");
        if (!string.Equals(approval.TenantId, tenantId, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("The agent approval belongs to a different tenant.");
        }

        if (approval.Status != AgentChatApprovalStatus.Pending)
        {
            if (approved == (approval.Status == AgentChatApprovalStatus.Approved))
            {
                // Retried decision (for example an outbox redelivery after a crash between the
                // decision write and the resume): converge by replaying the delivery and drive.
                try
                {
                    await DeliverAndDriveAsync(approval, cancellationToken);
                }
                catch (InvalidOperationException)
                {
                    // The run already ended or no longer waits for this approval; the decision stands.
                }

                return approval;
            }

            throw new InvalidOperationException(
                $"The agent approval is already '{AgentChatMapper.Status(approval.Status)}'.");
        }

        if (string.Equals(approval.RequesterId, deciderId, StringComparison.Ordinal))
        {
            throw new CrestPermissionException(
                "AgentChat.ApprovalDecide", "The requester cannot decide their own agent approval.");
        }

        var now = clock.GetUtcNow();
        var decided = approval with
        {
            Status = approved ? AgentChatApprovalStatus.Approved : AgentChatApprovalStatus.Rejected,
            DecidedBy = deciderId,
            Comment = string.IsNullOrWhiteSpace(comment) ? null : comment.Trim(),
            DecidedAt = now
        };
        await store.SaveApprovalAsync(decided, cancellationToken);
        await observer.OnApprovalDecidedAsync(decided, cancellationToken);
        await DeliverAndDriveAsync(decided, cancellationToken);
        return decided;
    }

    private async Task DeliverAndDriveAsync(
        AgentChatApprovalRecord approval, CancellationToken cancellationToken)
    {
        var approved = approval.Status == AgentChatApprovalStatus.Approved;
        var key = new AgentExecutionKey(approval.TenantId, approval.RunId);
        var execution = await executions.FindAsync(key, cancellationToken)
                        ?? throw new InvalidOperationException("The agent run does not exist.");
        if (!execution.Runs.TryGetValue(approval.RunId, out var run))
        {
            throw new InvalidOperationException("The agent run does not exist.");
        }

        if (run.Result is not null)
        {
            throw new InvalidOperationException("The agent run has already ended.");
        }

        var eventId = $"agent-approval:{approval.Id:D}:{(approved ? "approved" : "rejected")}";
        var deliveryRecorded = run.Resumptions.Any(entry =>
            entry.Wait.WaitId == approval.WaitId &&
            string.Equals(entry.Delivery.EventId, eventId, StringComparison.Ordinal));

        if (run.Wait is { } wait && wait.WaitId == approval.WaitId)
        {
            var delivery = new AgentEventDelivery(
                eventId,
                approval.TenantId,
                wait.Selector,
                new AgentArtifactReference(approval.Id.ToString("D"),
                    DecisionHash(approval, approved, approval.Comment, approval.DecidedBy!,
                        approval.DecidedAt ?? clock.GetUtcNow())));
            await coordinator.ResumeAsync(key, approval.RunId, approval.WaitId, delivery, cancellationToken);

            AgentChatEvents.PublishApproval(events, approval.SessionId, AgentChatEventTypes.ApprovalDecided,
                AgentChatMapper.ToDto(approval), clock);
            logger.LogInformation(
                "Agent approval {ApprovalId} {Decision} by {Decider} for run {RunId}.",
                approval.Id, approved ? "approved" : "rejected", approval.DecidedBy, approval.RunId);
        }
        else if (!deliveryRecorded)
        {
            throw new InvalidOperationException("The agent run is not waiting for this approval.");
        }

        var session = await store.GetSessionAsync(approval.SessionId, cancellationToken)
                      ?? throw new InvalidOperationException("The agent session does not exist.");
        var running = session with { Status = AgentChatSessionStatus.Running, UpdatedAt = clock.GetUtcNow() };
        await store.UpdateSessionAsync(running, cancellationToken);
        AgentChatEvents.PublishSession(events, session.Id,
            AgentChatMapper.ToDto(running, (await store.ListMessagesAsync(session.Id, cancellationToken)).Count),
            clock);

        await runner.DriveAsync(running, run.Owner, cancellationToken);
    }

    private static string DecisionHash(
        AgentChatApprovalRecord approval, bool approved, string? comment, string deciderId, DateTimeOffset at)
        => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{approval.Id:D}|{approved}|{comment?.Trim()}|{deciderId}|{at:O}")));
}
