using CrestCreates.Authorization.Abstractions;
using CrestCreates.Core.Abstractions.Identity;
using CrestCreates.Data.Abstractions;
using CrestCreates.HumanTask.Abstractions;
using CrestCreates.MultiTenancy.Abstract;
using CrestCreates.Runtime.Delivery.Abstractions.Activation;
using CrestCreates.Runtime.Delivery.Abstractions.Handlers;
using CrestCreates.Runtime.Persistence.Abstractions.State;
using EnterpriseManagement.Application.Contracts.Events;
using EnterpriseManagement.Application.Contracts.Interfaces;
using EnterpriseManagement.Domain.Shared.Constants;
using EnterpriseManagement.Domain.Shared.Enums;
using EnterpriseManagement.Domain.Shared.Permissions;

namespace EnterpriseManagement.Application.Approval;

/// <summary>
/// OA 通用审批决策的唯一回写路径：HumanTask 完成经事务性 Outbox 投递，
/// 按决策事实中的单据类型（leave|expense）在 PalORM 帧内幂等应用
/// （同一事实 = Duplicate，不同事实 = Conflict）。
/// </summary>
[GenerateOutboxConsumerActivation]
public sealed partial class OaApprovalDecisionConsumer : IOutboxRequiredConsumer<HumanTaskCompletedEvent>
{
    private static readonly PermissionName[] RequiredPermissions =
    [
        new(ErpPermissions.HumanTasks.Complete)
    ];
    private static readonly SystemSubject SystemActor = new("erp.consumer.oa-decision", RequiredPermissions);
    private readonly ICurrentTenant _currentTenant;
    private readonly IRuntimeStateContractRegistry _stateRegistry;
    private readonly IOaRepository _repository;
    private readonly IUnitOfWorkManager _unitOfWorkManager;
    private readonly ISystemSubjectExecutionScope _systemScopes;
    private readonly IPermissionChecker _permissionChecker;

    public OaApprovalDecisionConsumer(
        ICurrentTenant currentTenant,
        IRuntimeStateContractRegistry stateRegistry,
        IOaRepository repository,
        IUnitOfWorkManager unitOfWorkManager,
        ISystemSubjectExecutionScope systemScopes,
        IPermissionChecker permissionChecker)
    {
        _currentTenant = currentTenant;
        _stateRegistry = stateRegistry;
        _repository = repository;
        _unitOfWorkManager = unitOfWorkManager;
        _systemScopes = systemScopes;
        _permissionChecker = permissionChecker;
    }

    public const string ConsumerIdValue = ErpContractIds.OaDecisionConsumerId;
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

        OaApprovalDecisionFact fact;
        try
        {
            fact = payload.Result is null
                ? throw new InvalidOperationException("missing result")
                : _stateRegistry.Restore<OaApprovalDecisionFact>(payload.Result);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return OutboxRequiredConsumerResult.Conflict(
                "ERP_OA_DECISION_PAYLOAD_INVALID",
                "HumanTask completion does not contain the admitted OA approval decision fact.");
        }

        if (!Guid.TryParse(fact.DocumentId, out var documentId))
        {
            return OutboxRequiredConsumerResult.Conflict(
                "ERP_OA_DECISION_PAYLOAD_INVALID",
                "The decision fact carries no valid OA document identity.");
        }

        var approval = string.Equals(payload.Outcome, "Approve", StringComparison.Ordinal);
        var rejection = string.Equals(payload.Outcome, "Reject", StringComparison.Ordinal);
        if (!approval && !rejection)
        {
            return OutboxRequiredConsumerResult.Conflict(
                "ERP_OA_DECISION_INVALID",
                "Unsupported OA approval outcome.");
        }

        return await _unitOfWorkManager.ExecuteAsync(
            ct => ApplyAsync(fact, documentId, approval, ct),
            new UnitOfWorkOptions { Provider = OrmProvider.PalORM },
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<OutboxRequiredConsumerResult> ApplyAsync(
        OaApprovalDecisionFact fact,
        Guid documentId,
        bool approval,
        CancellationToken cancellationToken)
    {
        if (string.Equals(fact.DocumentType, ErpContractIds.OaDocumentTypeLeave, StringComparison.Ordinal))
        {
            var leave = await _repository.GetLeaveRequestAsync(documentId, cancellationToken).ConfigureAwait(false);
            if (leave is null)
            {
                return OutboxRequiredConsumerResult.Conflict(
                    "ERP_OA_LEAVE_NOT_FOUND",
                    $"The leave request '{documentId}' is unavailable.");
            }

            if (leave.Status is OaRequestStatus.Approved or OaRequestStatus.Rejected)
            {
                var sameDecision =
                    (approval && leave.Status == OaRequestStatus.Approved
                     || !approval && leave.Status == OaRequestStatus.Rejected)
                    && string.Equals(leave.ApproverId, fact.ApproverId, StringComparison.Ordinal)
                    && string.Equals(leave.DecisionComment, fact.Comment, StringComparison.Ordinal);
                return sameDecision
                    ? OutboxRequiredConsumerResult.Duplicate()
                    : OutboxRequiredConsumerResult.Conflict(
                        "ERP_OA_DECISION_CONFLICT",
                        "The leave request already carries a different durable decision identity.");
            }

            if (leave.Status != OaRequestStatus.PendingApproval)
            {
                return OutboxRequiredConsumerResult.Conflict(
                    "ERP_OA_DECISION_STATE_INVALID",
                    $"The leave request is in state '{leave.Status}' and has no pending approval decision.");
            }

            if (approval)
            {
                leave.Approve(fact.ApproverId, fact.Comment, fact.ApproverId);
            }
            else
            {
                leave.Reject(fact.ApproverId, fact.Comment, fact.ApproverId);
            }

            await _repository.UpdateLeaveRequestAsync(leave, cancellationToken).ConfigureAwait(false);
            return OutboxRequiredConsumerResult.Accepted();
        }

        if (string.Equals(fact.DocumentType, ErpContractIds.OaDocumentTypeExpense, StringComparison.Ordinal))
        {
            var claim = await _repository.GetExpenseClaimAsync(documentId, cancellationToken).ConfigureAwait(false);
            if (claim is null)
            {
                return OutboxRequiredConsumerResult.Conflict(
                    "ERP_OA_EXPENSE_NOT_FOUND",
                    $"The expense claim '{documentId}' is unavailable.");
            }

            if (claim.Status is OaRequestStatus.Approved or OaRequestStatus.Rejected)
            {
                var sameDecision =
                    (approval && claim.Status == OaRequestStatus.Approved
                     || !approval && claim.Status == OaRequestStatus.Rejected)
                    && string.Equals(claim.ApproverId, fact.ApproverId, StringComparison.Ordinal)
                    && string.Equals(claim.DecisionComment, fact.Comment, StringComparison.Ordinal);
                return sameDecision
                    ? OutboxRequiredConsumerResult.Duplicate()
                    : OutboxRequiredConsumerResult.Conflict(
                        "ERP_OA_DECISION_CONFLICT",
                        "The expense claim already carries a different durable decision identity.");
            }

            if (claim.Status != OaRequestStatus.PendingApproval)
            {
                return OutboxRequiredConsumerResult.Conflict(
                    "ERP_OA_DECISION_STATE_INVALID",
                    $"The expense claim is in state '{claim.Status}' and has no pending approval decision.");
            }

            if (approval)
            {
                claim.Approve(fact.ApproverId, fact.Comment, fact.ApproverId);
            }
            else
            {
                claim.Reject(fact.ApproverId, fact.Comment, fact.ApproverId);
            }

            await _repository.UpdateExpenseClaimAsync(claim, cancellationToken).ConfigureAwait(false);
            return OutboxRequiredConsumerResult.Accepted();
        }

        return OutboxRequiredConsumerResult.Conflict(
            "ERP_OA_DECISION_INVALID",
            $"Unsupported OA document type '{fact.DocumentType}'.");
    }
}
