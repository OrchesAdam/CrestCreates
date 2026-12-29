using CrestCreates.Authorization.Abstractions;
using CrestCreates.Core.Abstractions.Identity;
using CrestCreates.HumanTask.Abstractions;
using CrestCreates.MultiTenancy.Abstract;
using CrestCreates.Runtime.Delivery.Abstractions.Activation;
using CrestCreates.Runtime.Delivery.Abstractions.Handlers;
using CrestCreates.Runtime.Persistence.Abstractions.State;
using EnterpriseManagement.Application.Contracts.Events;
using EnterpriseManagement.Application.Contracts.Interfaces;
using EnterpriseManagement.Domain.Shared.Constants;
using EnterpriseManagement.Domain.Shared.Permissions;

namespace EnterpriseManagement.Application.Approval;

/// <summary>
/// Agent 工具审批决策的唯一回写路径：HumanTask 完成经事务性 Outbox 投递，消费者在租户帧内
/// 把决策交给框架审批服务（幂等；重试会重放恢复投递并继续回合）。
/// </summary>
[GenerateOutboxConsumerActivation]
public sealed partial class ErpAgentApprovalDecisionConsumer : IOutboxRequiredConsumer<HumanTaskCompletedEvent>
{
    private static readonly PermissionName[] RequiredPermissions =
    [
        new(ErpPermissions.HumanTasks.Complete)
    ];
    private static readonly SystemSubject SystemActor = new("erp.consumer.agent-decision", RequiredPermissions);
    private readonly ICurrentTenant _currentTenant;
    private readonly IRuntimeStateContractRegistry _stateRegistry;
    private readonly IAgentApprovalGateway _gateway;
    private readonly ISystemSubjectExecutionScope _systemScopes;
    private readonly IPermissionChecker _permissionChecker;

    public ErpAgentApprovalDecisionConsumer(
        ICurrentTenant currentTenant,
        IRuntimeStateContractRegistry stateRegistry,
        IAgentApprovalGateway gateway,
        ISystemSubjectExecutionScope systemScopes,
        IPermissionChecker permissionChecker)
    {
        _currentTenant = currentTenant;
        _stateRegistry = stateRegistry;
        _gateway = gateway;
        _systemScopes = systemScopes;
        _permissionChecker = permissionChecker;
    }

    public const string ConsumerIdValue = ErpContractIds.AgentDecisionConsumerId;
    public string ConsumerId => ConsumerIdValue;

    public async ValueTask<OutboxRequiredConsumerResult> ConsumeAsync(
        HumanTaskCompletedEvent payload,
        OutboxDeliveryContext context,
        CancellationToken cancellationToken = default)
    {
        // Outbox delivery runs in a bare DI scope: establish the persisted tenant before frame access.
        using var tenantScope = await _currentTenant.ChangeAsync(payload.HumanTaskKey.TenantId ?? string.Empty);
        using var systemFrame = _systemScopes.Begin(SystemActor, payload.HumanTaskKey.TenantId);
        await _permissionChecker.CheckAsync(RequiredPermissions[0]);

        ErpAgentApprovalFact fact;
        try
        {
            fact = payload.Result is null
                ? throw new InvalidOperationException("missing result")
                : _stateRegistry.Restore<ErpAgentApprovalFact>(payload.Result);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return OutboxRequiredConsumerResult.Conflict(
                "ERP_AGENT_APPROVAL_PAYLOAD_INVALID",
                "HumanTask completion does not contain the admitted agent approval decision fact.");
        }

        if (!Guid.TryParse(fact.ApprovalId, out var approvalId))
        {
            return OutboxRequiredConsumerResult.Conflict(
                "ERP_AGENT_APPROVAL_PAYLOAD_INVALID",
                "The decision fact carries no valid agent approval identity.");
        }

        var approval = string.Equals(payload.Outcome, "Approve", StringComparison.Ordinal);
        var rejection = string.Equals(payload.Outcome, "Reject", StringComparison.Ordinal);
        if (!approval && !rejection)
        {
            return OutboxRequiredConsumerResult.Conflict(
                "ERP_AGENT_APPROVAL_INVALID",
                "Unsupported agent approval outcome.");
        }

        try
        {
            await _gateway.DecideAsync(approvalId, fact.ApproverId, approval, fact.Comment, cancellationToken)
                .ConfigureAwait(false);
            return OutboxRequiredConsumerResult.Accepted();
        }
        catch (InvalidOperationException exception)
        {
            return OutboxRequiredConsumerResult.Conflict(
                "ERP_AGENT_APPROVAL_DECISION_INVALID", exception.Message);
        }
        catch (CrestPermissionException exception)
        {
            return OutboxRequiredConsumerResult.Conflict(
                "ERP_AGENT_APPROVAL_DECISION_DENIED", exception.Message);
        }
    }
}
