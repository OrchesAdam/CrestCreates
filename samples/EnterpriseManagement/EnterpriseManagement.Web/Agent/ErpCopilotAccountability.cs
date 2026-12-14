using System.Collections.Immutable;
using CrestCreates.Accountability.Abstractions.Contracts;
using CrestCreates.Accountability.Abstractions.Identity;
using CrestCreates.Accountability.Abstractions.Recording;
using CrestCreates.Accountability.Abstractions.Semantics;
using CrestCreates.Agent.Orchestration;
using CrestCreates.Platform.Agent.Runtime;
using EnterpriseManagement.Domain.Shared.Constants;
using Microsoft.Extensions.Logging;

namespace EnterpriseManagement.Web.Agent;

/// <summary>
/// P3.4 accountability evidence for agent tool execution: every executed or skipped (rejected
/// approval) tool becomes a canonical audit envelope attributed to the run actor, carrying the
/// session/run/approval identities as evidence references. Audit failures never fail the run.
/// </summary>
public sealed class ErpCopilotAccountability(
    IAuditRecorder recorder,
    IAuditIdentityGenerator identity,
    TimeProvider clock,
    ILogger<ErpCopilotAccountability> logger) : IAgentChatAccountability
{
    public async ValueTask OnToolExecutedAsync(
        AgentChatSessionRecord session,
        Guid runId,
        int round,
        AgentToolSelection selection,
        AgentToolObservation observation,
        Guid? approvalId,
        CancellationToken cancellationToken)
    {
        try
        {
            var evidence = ImmutableArray.CreateBuilder<AuditEvidenceReference>(3);
            evidence.Add(new AuditEvidenceReference { Kind = "agent-session", Id = session.Id.ToString("D") });
            evidence.Add(new AuditEvidenceReference { Kind = "agent-run", Id = runId.ToString("D") });
            if (approvalId is { } approval)
            {
                evidence.Add(new AuditEvidenceReference { Kind = "agent-approval", Id = approval.ToString("D") });
            }

            var envelope = new AuditEnvelope
            {
                AuditId = identity.CreateAuditId(),
                OccurredAt = clock.GetUtcNow(),
                TenantId = session.TenantId,
                CorrelationId = runId.ToString("D"),
                CausationId = approvalId?.ToString("D"),
                Actor = new AuditActor { Kind = AuditActorKinds.Agent, Id = session.OwnerId },
                Action = new AuditAction { Kind = ErpContractIds.AgentToolAuditAction, Name = selection.Name },
                Target = new AuditTarget { Kind = ErpContractIds.AgentToolAuditAction, Id = selection.Name },
                Outcome = new AuditOutcome
                {
                    Status = observation.Succeeded ? AuditOutcomeStatuses.Succeeded : AuditOutcomeStatuses.Failed,
                    Code = observation.Code
                },
                Runtime = new AuditRuntimeContext
                {
                    InvocationSource = AuditInvocationSources.Agent,
                    ExecutionId = runId.ToString("D"),
                    References = []
                },
                Evidence = evidence.ToImmutable(),
                Tags = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["agent.session"] = session.Id.ToString("D"),
                    ["agent.run"] = runId.ToString("D"),
                    ["agent.round"] = (round + 1).ToString()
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
                "Agent tool evidence recording failed for run {RunId} tool {Tool}.", runId, selection.Name);
        }
    }
}
