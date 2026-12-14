using CrestCreates.MultiTenancy.Abstract;
using CrestCreates.Platform.Agent.Runtime;
using EnterpriseManagement.Application.Contracts.Interfaces;

namespace EnterpriseManagement.Web.Approval;

/// <summary>
/// Host adapter from the ERP approval chain to the framework agent approval service.
/// Lookups are tenant-scoped here; the framework service re-checks tenant, requester identity
/// and run/wait correlation when a decision is applied.
/// </summary>
public sealed class ErpAgentApprovalGateway(
    IAgentChatStore store,
    IAgentChatApprovalService approvals,
    ICurrentTenant currentTenant) : IAgentApprovalGateway
{
    public async Task<AgentApprovalView?> FindAsync(
        Guid approvalId, CancellationToken cancellationToken = default)
    {
        var approval = await store.GetApprovalAsync(approvalId, cancellationToken).ConfigureAwait(false);
        if (approval is null
            || !string.Equals(approval.TenantId, currentTenant.Id, StringComparison.Ordinal))
        {
            return null;
        }

        return new AgentApprovalView
        {
            ApprovalId = approval.Id,
            Status = Status(approval.Status),
            RequesterId = approval.RequesterId,
            Title = approval.Title,
            Summary = approval.Summary,
            ToolName = approval.ToolName
        };
    }

    public Task DecideAsync(
        Guid approvalId, string deciderId, bool approved, string? comment,
        CancellationToken cancellationToken = default)
        => approvals.DecideAsync(
            approvalId, currentTenant.Id ?? string.Empty, deciderId, approved, comment, cancellationToken);

    private static string Status(AgentChatApprovalStatus status) => status switch
    {
        AgentChatApprovalStatus.Pending => "pending",
        AgentChatApprovalStatus.Approved => "approved",
        AgentChatApprovalStatus.Rejected => "rejected",
        _ => "cancelled"
    };
}
