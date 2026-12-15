using CrestCreates.Authorization.Abstractions;
using CrestCreates.Domain.Shared.Attributes;
using CrestCreates.Domain.Shared.Exceptions;
using CrestCreates.MultiTenancy.Abstract;
using CrestCreates.Platform.Agent.Contracts;
using CrestCreates.Platform.Agent.Runtime;

namespace CrestCreates.Platform.Agent.Services;

[CrestService]
public sealed class AgentChatApprovalAppService(
    IAgentChatStore store,
    IAgentChatApprovalService approvalCoordinator,
    IPermissionChecker permissions,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant) : IAgentChatApprovalAppService
{
    public async Task<IReadOnlyList<AgentChatApprovalDto>> GetPendingAsync(
        CancellationToken cancellationToken = default)
    {
        await permissions.CheckAsync(AgentChatPermissions.ApprovalSearch);
        var tenantId = RequireTenantId();
        var approvals = await store.ListPendingApprovalsAsync(tenantId, cancellationToken);
        return approvals.Select(AgentChatMapper.ToDto).ToList();
    }

    public async Task<AgentChatApprovalDto> DecideAsync(
        Guid approvalId, DecideAgentChatApprovalInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        await permissions.CheckAsync(AgentChatPermissions.ApprovalDecide);
        var tenantId = RequireTenantId();
        var deciderId = RequireUserId();
        var approval = await store.GetApprovalAsync(approvalId, cancellationToken);
        if (approval is null || !string.Equals(approval.TenantId, tenantId, StringComparison.Ordinal))
        {
            throw new CrestEntityNotFoundException("AgentChatApproval", approvalId);
        }

        var decided = await approvalCoordinator.DecideAsync(
            approvalId, tenantId, deciderId, input.Approved, input.Comment, cancellationToken);
        return AgentChatMapper.ToDto(decided);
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
