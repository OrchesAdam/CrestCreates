using System.Collections.Immutable;
using CrestCreates.Accountability.Abstractions.Contracts;
using CrestCreates.Accountability.Abstractions.Identity;
using CrestCreates.Accountability.Abstractions.Recording;
using CrestCreates.Accountability.Abstractions.Semantics;
using CrestCreates.Platform.Agent.Runtime;
using EnterpriseManagement.Application.Approval;
using EnterpriseManagement.Domain.Shared.Constants;
using Microsoft.Extensions.Logging;

namespace EnterpriseManagement.Web.Agent;

/// <summary>
/// Materializes the framework agent approval as an ERP HumanTask so the approval center (and the
/// oa-approver role) is the single human decision surface. The decision write-back happens in the
/// outbox consumer; this observer starts the workflow when the approval is created and records
/// the approval evidence (requested / decided) into the accountability pipeline.
/// </summary>
public sealed class ErpAgentApprovalObserver(
    ErpAgentApprovalOrchestrator orchestrator,
    IAuditRecorder recorder,
    IAuditIdentityGenerator identity,
    TimeProvider clock,
    ILogger<ErpAgentApprovalObserver> logger) : IAgentChatApprovalObserver
{
    public async ValueTask OnApprovalCreatedAsync(
        AgentChatApprovalRecord approval, CancellationToken cancellationToken)
    {
        await orchestrator.StartAsync(approval.Id, approval.TenantId, cancellationToken).ConfigureAwait(false);
        await RecordAsync(
            approval, ErpContractIds.AgentApprovalRequiredAction, approval.RequesterId,
            AuditOutcomeStatuses.Succeeded, "PENDING", cancellationToken);
    }

    public async ValueTask OnApprovalDecidedAsync(
        AgentChatApprovalRecord approval, CancellationToken cancellationToken)
    {
        var approved = approval.Status == AgentChatApprovalStatus.Approved;
        await RecordAsync(
            approval, ErpContractIds.AgentApprovalDecidedAction, approval.DecidedBy ?? approval.RequesterId,
            approved ? AuditOutcomeStatuses.Succeeded : AuditOutcomeStatuses.Rejected,
            approved ? "APPROVED" : "REJECTED", cancellationToken);
    }

    private async ValueTask RecordAsync(
        AgentChatApprovalRecord approval,
        string actionName,
        string actorId,
        string status,
        string code,
        CancellationToken cancellationToken)
    {
        try
        {
            var envelope = new AuditEnvelope
            {
                AuditId = identity.CreateAuditId(),
                OccurredAt = clock.GetUtcNow(),
                TenantId = approval.TenantId,
                CorrelationId = approval.RunId.ToString("D"),
                CausationId = approval.Id.ToString("D"),
                Actor = new AuditActor { Kind = AuditActorKinds.Agent, Id = actorId },
                Action = new AuditAction { Kind = ErpContractIds.AgentApprovalAuditAction, Name = actionName },
                Target = new AuditTarget { Kind = "agent-approval", Id = approval.Id.ToString("D") },
                Outcome = new AuditOutcome { Status = status, Code = code },
                Runtime = new AuditRuntimeContext
                {
                    InvocationSource = AuditInvocationSources.Agent,
                    ExecutionId = approval.RunId.ToString("D"),
                    References = []
                },
                Evidence =
                [
                    new AuditEvidenceReference { Kind = "agent-session", Id = approval.SessionId.ToString("D") },
                    new AuditEvidenceReference { Kind = "agent-run", Id = approval.RunId.ToString("D") }
                ],
                Tags = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["agent.approval"] = approval.Id.ToString("D"),
                    ["agent.tool"] = approval.ToolName
                }.ToImmutableSortedDictionary(StringComparer.Ordinal)
            };
            await recorder.RecordAsync(envelope, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception,
                "Agent approval evidence recording failed for approval {ApprovalId}.", approval.Id);
        }
    }
}
