using CrestCreates.HumanTask.Abstractions;
using CrestCreates.Runtime.Persistence.Abstractions.Keys;
using CrestCreates.Runtime.Persistence.Abstractions.State;
using CrestCreates.Workflow;
using CrestCreates.Workflow.Abstractions;
using EnterpriseManagement.Domain.Shared.Constants;

namespace EnterpriseManagement.Application.Approval;

/// <summary>启动 OA 通用审批工作流并返回关联的工作流任务身份。</summary>
public sealed class OaApprovalOrchestrator(
    IWorkflowEngine workflowEngine,
    IHumanTaskInstanceStore tasks,
    IRuntimeStateContractRegistry stateRegistry,
    IWorkflowAbortService abortService)
{
    public async Task<ErpApprovalWorkflowLease> StartAsync(
        string documentType,
        Guid documentId,
        string tenantId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(documentType);
        if (documentId == Guid.Empty)
            throw new ArgumentException("DocumentId is required.", nameof(documentId));

        var workflow = await workflowEngine.ExecuteAsync(
            new WorkflowExecutionRequest
            {
                WorkflowId = ErpContractIds.OaApprovalWorkflow,
                TenantId = string.IsNullOrWhiteSpace(tenantId) ? null : tenantId,
                InputVariables = new Dictionary<string, RuntimeStateValue>
                {
                    ["oaDocumentType"] = stateRegistry.Capture(documentType),
                    ["oaDocumentId"] = stateRegistry.Capture(documentId)
                }
            },
            cancellationToken).ConfigureAwait(false);

        var pending = await tasks.GetPendingByWorkflowAsync(workflow.Key, cancellationToken).ConfigureAwait(false);
        if (workflow.Status != WorkflowInstanceStatus.Suspended
            || string.IsNullOrWhiteSpace(workflow.WaitingHumanTaskId)
            || pending.Count != 1
            || !string.Equals(pending[0].Id, workflow.WaitingHumanTaskId, StringComparison.Ordinal)
            || workflow.WaitingHumanTaskKey is not { } humanTaskKey)
        {
            throw new InvalidOperationException(
                "OA approval workflow must suspend with exactly one correlated pending HumanTask.");
        }

        return new ErpApprovalWorkflowLease(workflow.Key, humanTaskKey);
    }

    public Task AbortAsync(
        ErpApprovalWorkflowLease lease,
        string reason,
        CancellationToken cancellationToken = default)
        => abortService.AbortAsync(
            lease.WorkflowKey,
            lease.HumanTaskKey,
            reason,
            $"erp-oa-abort-{Guid.NewGuid():N}",
            cancellationToken);
}
