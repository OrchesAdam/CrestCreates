using CrestCreates.HumanTask.Abstractions;
using CrestCreates.Runtime.Persistence.Abstractions.Keys;
using CrestCreates.Runtime.Persistence.Abstractions.State;
using CrestCreates.Workflow;
using CrestCreates.Workflow.Abstractions;
using EnterpriseManagement.Domain.Shared.Constants;

namespace EnterpriseManagement.Application.Approval;

/// <summary>启动 Agent 工具审批工作流并返回关联的工作流任务身份（载体仅是审批身份）。</summary>
public sealed class ErpAgentApprovalOrchestrator(
    IWorkflowEngine workflowEngine,
    IHumanTaskInstanceStore tasks,
    IRuntimeStateContractRegistry stateRegistry,
    IWorkflowAbortService abortService)
{
    public async Task<ErpApprovalWorkflowLease> StartAsync(
        Guid approvalId,
        string tenantId,
        CancellationToken cancellationToken = default)
    {
        if (approvalId == Guid.Empty)
            throw new ArgumentException("ApprovalId is required.", nameof(approvalId));

        var workflow = await workflowEngine.ExecuteAsync(
            new WorkflowExecutionRequest
            {
                WorkflowId = ErpContractIds.AgentApprovalWorkflow,
                TenantId = string.IsNullOrWhiteSpace(tenantId) ? null : tenantId,
                InputVariables = new Dictionary<string, RuntimeStateValue>
                {
                    ["agentApprovalId"] = stateRegistry.Capture(approvalId)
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
                "Agent approval workflow must suspend with exactly one correlated pending HumanTask.");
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
            $"erp-agent-abort-{Guid.NewGuid():N}",
            cancellationToken);
}
