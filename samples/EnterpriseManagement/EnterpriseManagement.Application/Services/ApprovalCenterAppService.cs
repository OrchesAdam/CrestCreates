using Microsoft.EntityFrameworkCore;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.Data.Abstractions;
using CrestCreates.Domain.Repositories;
using CrestCreates.Domain.Repositories.Permission;
using CrestCreates.Domain.Shared.Attributes;
using CrestCreates.HumanTask.Abstractions;
using CrestCreates.MultiTenancy.Abstract;
using CrestCreates.Runtime.Persistence.Abstractions.Keys;
using CrestCreates.Runtime.Persistence.Abstractions.State;
using EnterpriseManagement.Application.Contracts.DTOs;
using EnterpriseManagement.Application.Contracts.Events;
using EnterpriseManagement.Application.Contracts.Interfaces;
using EnterpriseManagement.Domain.Entities;
using EnterpriseManagement.Domain.Shared.Constants;
using EnterpriseManagement.Domain.Shared.Enums;
using EnterpriseManagement.Domain.Shared.Permissions;

namespace EnterpriseManagement.Application.Services;

/// <summary>
/// HTTP projection over the formal HumanTask runtime. Decisions are completed through
/// IHumanTaskRuntime and delivered by the transactional outbox; write-back happens only in the
/// decision consumers (requisition / OA), never here. The OA tasks share one generic
/// HumanTask whose input bag carries the document type and identity.
/// </summary>
[CrestService]
[CapabilityCompatibilityProjection(
    ContractType = typeof(IApprovalCenterAppService),
    RegistrationMode = HttpProjectionRegistrationMode.ExplicitHost,
    RoutePrefix = "api/approval-center",
    CapabilityIdPrefix = "compat.appservice.approval-center")]
public class ApprovalCenterAppService : IApprovalCenterAppService
{
    private readonly IHumanTaskInstanceStore _taskStore;
    private readonly IHumanTaskRuntime _humanTaskRuntime;
    private readonly IRuntimeStateContractRegistry _stateRegistry;
    private readonly ICurrentTenant _currentTenant;
    private readonly ICurrentUser _currentUser;
    private readonly IPermissionChecker _permissionChecker;
    private readonly ICrestRepositoryBase<PurchaseRequisition, Guid> _requisitionRepository;
    private readonly IOaRepository _oaRepository;
    private readonly IUnitOfWorkManager _unitOfWorkManager;
    private readonly IAgentApprovalGateway _agentApprovals;
    private readonly IUserRepository _users;
    private readonly ICrestRepositoryBase<Material, Guid>? _materials;

    public ApprovalCenterAppService(
        IHumanTaskInstanceStore taskStore,
        IHumanTaskRuntime humanTaskRuntime,
        IRuntimeStateContractRegistry stateRegistry,
        ICurrentTenant currentTenant,
        ICurrentUser currentUser,
        IPermissionChecker permissionChecker,
        ICrestRepositoryBase<PurchaseRequisition, Guid> requisitionRepository,
        IOaRepository oaRepository,
        IUnitOfWorkManager unitOfWorkManager,
        IAgentApprovalGateway agentApprovals,
        IUserRepository users,
        ICrestRepositoryBase<Material, Guid>? materials = null)
    {
        _taskStore = taskStore;
        _humanTaskRuntime = humanTaskRuntime;
        _stateRegistry = stateRegistry;
        _currentTenant = currentTenant;
        _currentUser = currentUser;
        _permissionChecker = permissionChecker;
        _requisitionRepository = requisitionRepository;
        _oaRepository = oaRepository;
        _unitOfWorkManager = unitOfWorkManager;
        _agentApprovals = agentApprovals;
        _users = users;
        _materials = materials;
    }

    public async Task<IReadOnlyList<ApprovalTaskDto>> GetTasksAsync(CancellationToken cancellationToken = default)
    {
        await _permissionChecker.CheckAsync(ErpPermissions.HumanTasks.Search);
        var scope = new RuntimeTenantScope(_currentTenant.Id);
        var byProcurementRole = await _taskStore.GetPendingByCandidateRoleAsync(
            scope, ErpContractIds.ProcurementManagerRole, cancellationToken);
        var byOaRole = await _taskStore.GetPendingByCandidateRoleAsync(
            scope, ErpContractIds.OaApproverRole, cancellationToken);
        var byAssignee = await _taskStore.GetPendingByAssigneeAsync(scope, _currentUser.Id, cancellationToken);

        var tasks = byProcurementRole.Where(_ => HasRole(ErpContractIds.ProcurementManagerRole))
            .Concat(byOaRole.Where(_ => HasRole(ErpContractIds.OaApproverRole)))
            .Concat(byAssignee)
            .GroupBy(task => task.Key.InstanceId, StringComparer.Ordinal)
            .Select(group => group.First())
            .OrderBy(task => task.CreatedAt)
            .ToList();

        var results = new List<ApprovalTaskDto>(tasks.Count);
        foreach (var task in tasks)
        {
            var dto = await BuildDtoAsync(task, cancellationToken);
            if (dto is not null)
            {
                results.Add(dto);
            }
        }

        return results;
    }

    public async Task<ApprovalTaskDto?> GetTaskAsync(string id, CancellationToken cancellationToken = default)
    {
        await _permissionChecker.CheckAsync(ErpPermissions.HumanTasks.Get);
        var task = await _taskStore.GetAsync(new RuntimeInstanceKey(_currentTenant.Id, id), cancellationToken);
        return task is null ? null : await BuildDtoAsync(task, cancellationToken);
    }

    public Task<ApprovalTaskDto> ApproveAsync(string id, ApprovalDecisionInput input, CancellationToken cancellationToken = default)
        => CompleteDecisionAsync(id, "Approve", input.Comment, cancellationToken);

    public Task<ApprovalTaskDto> RejectAsync(string id, ApprovalDecisionInput input, CancellationToken cancellationToken = default)
        => CompleteDecisionAsync(id, "Reject", input.Comment, cancellationToken);

    private async Task<ApprovalTaskDto> CompleteDecisionAsync(
        string id, string outcome, string comment, CancellationToken cancellationToken)
    {
        await _permissionChecker.CheckAsync(ErpPermissions.HumanTasks.Complete);
        var task = await _taskStore.GetAsync(new RuntimeInstanceKey(_currentTenant.Id, id), cancellationToken)
                   ?? throw new KeyNotFoundException($"审批任务不存在: {id}");
        if (task.Status is not (HumanTaskInstanceStatus.Created or HumanTaskInstanceStatus.Assigned))
        {
            throw new InvalidOperationException("该审批任务不是待办状态。");
        }

        if (TryRestoreOaDocument(task.Input, out var documentType, out var documentId))
        {
            return await CompleteOaDecisionAsync(task, documentType, documentId, outcome, comment, cancellationToken);
        }

        if (RestoreAgentApprovalId(task.Input) is { } agentApprovalId)
        {
            return await CompleteAgentDecisionAsync(task, agentApprovalId, outcome, comment, cancellationToken);
        }

        return await CompleteRequisitionDecisionAsync(task, outcome, comment, cancellationToken);
    }

    private async Task<ApprovalTaskDto> CompleteAgentDecisionAsync(
        HumanTaskInstance task,
        Guid approvalId,
        string outcome,
        string comment,
        CancellationToken cancellationToken)
    {
        if (!HasRole(ErpContractIds.OaApproverRole))
        {
            throw new UnauthorizedAccessException($"需要 {ErpContractIds.OaApproverRole} 角色才能审批 Agent 工具调用。");
        }

        var approval = await _agentApprovals.FindAsync(approvalId, cancellationToken)
                       ?? throw new KeyNotFoundException($"Agent 审批不存在: {approvalId}");
        if (!string.Equals(approval.Status, "pending", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("该 Agent 审批已处理，不能重复决策。");
        }

        if (string.Equals(approval.RequesterId, _currentUser.Id, StringComparison.Ordinal))
        {
            throw new UnauthorizedAccessException("发起人不能审批自己发起的 Agent 工具调用。");
        }

        await _humanTaskRuntime.CompleteAsync(new HumanTaskCompletionRequest
        {
            HumanTaskKey = task.Key,
            Outcome = outcome,
            ActorId = _currentUser.Id,
            ActorRoles = _currentUser.Roles,
            Result = _stateRegistry.Capture(new ErpAgentApprovalFact
            {
                ApprovalId = approvalId.ToString(),
                ApproverId = _currentUser.Id,
                Comment = comment
            })
        }, cancellationToken);

        return new ApprovalTaskDto
        {
            HumanTaskId = task.Id,
            TaskType = ErpContractIds.AgentApprovalTaskType,
            DocumentTitle = approval.Title,
            ToolName = approval.ToolName,
            AgentApprovalId = approval.ApprovalId,
            RequesterId = approval.RequesterId,
            CreatedAt = task.CreatedAt
        };
    }

    private async Task<ApprovalTaskDto> CompleteOaDecisionAsync(
        HumanTaskInstance task,
        string documentType,
        Guid documentId,
        string outcome,
        string comment,
        CancellationToken cancellationToken)
    {
        if (!HasRole(ErpContractIds.OaApproverRole))
        {
            throw new UnauthorizedAccessException($"需要 {ErpContractIds.OaApproverRole} 角色才能审批 OA 单据。");
        }

        var document = await LoadOaDocumentAsync(documentType, documentId, cancellationToken)
                       ?? throw new KeyNotFoundException($"OA 单据不存在: {documentType}/{documentId}");
        if (string.Equals(document.RequesterId, _currentUser.Id, StringComparison.Ordinal))
        {
            throw new UnauthorizedAccessException("申请人不能审批自己的单据。");
        }
        if (document.Status != OaRequestStatus.PendingApproval)
        {
            throw new InvalidOperationException("该 OA 单据不是待审批状态。");
        }

        await _humanTaskRuntime.CompleteAsync(new HumanTaskCompletionRequest
        {
            HumanTaskKey = task.Key,
            Outcome = outcome,
            ActorId = _currentUser.Id,
            ActorRoles = _currentUser.Roles,
            Result = _stateRegistry.Capture(new OaApprovalDecisionFact
            {
                DocumentType = documentType,
                DocumentId = documentId.ToString(),
                ApproverId = _currentUser.Id,
                Comment = comment
            })
        }, cancellationToken);

        return new ApprovalTaskDto
        {
            HumanTaskId = task.Id,
            TaskType = documentType,
            DocumentTitle = document.Title,
            Amount = document.Amount,
            RequesterId = document.RequesterId,
            CreatedAt = task.CreatedAt
        };
    }

    private async Task<ApprovalTaskDto> CompleteRequisitionDecisionAsync(
        HumanTaskInstance task,
        string outcome,
        string comment,
        CancellationToken cancellationToken)
    {
        var requisitionId = RestoreRequisitionId(task.Input)
                            ?? throw new InvalidOperationException("审批任务缺少单据身份。");
        var requisition = await _requisitionRepository.GetAsync(requisitionId, cancellationToken)
                          ?? throw new KeyNotFoundException($"请购单不存在: {requisitionId}");

        if (!HasRole(ErpContractIds.ProcurementManagerRole))
        {
            throw new UnauthorizedAccessException("需要 procurement-manager 角色才能审批。");
        }

        if (string.Equals(requisition.RequesterId, _currentUser.Id, StringComparison.Ordinal))
        {
            throw new UnauthorizedAccessException("请购人不能审批自己的请购单。");
        }

        await _humanTaskRuntime.CompleteAsync(new HumanTaskCompletionRequest
        {
            HumanTaskKey = task.Key,
            Outcome = outcome,
            ActorId = _currentUser.Id,
            ActorRoles = _currentUser.Roles,
            Result = _stateRegistry.Capture(new ErpRequisitionDecisionFact
            {
                RequisitionId = requisitionId.ToString(),
                ApproverId = _currentUser.Id,
                Comment = comment
            })
        }, cancellationToken);

        return new ApprovalTaskDto
        {
            HumanTaskId = task.Id,
            TaskType = "requisition",
            RequisitionId = requisition.Id,
            RequisitionNumber = requisition.Number,
            Amount = requisition.TotalAmount,
            RequesterId = requisition.RequesterId,
            CreatedAt = task.CreatedAt
        };
    }

    private bool HasRole(string role)
        => Array.Exists(_currentUser.Roles,
            candidate => string.Equals(candidate, role, StringComparison.OrdinalIgnoreCase));

    private async Task<ApprovalTaskDto?> BuildDtoAsync(HumanTaskInstance task, CancellationToken cancellationToken)
    {
        if (TryRestoreOaDocument(task.Input, out var documentType, out var documentId))
        {
            var document = await LoadOaDocumentAsync(documentType, documentId, cancellationToken);
            return document is null
                ? null
                : new ApprovalTaskDto
                {
                    HumanTaskId = task.Id,
                    TaskType = documentType,
                    DocumentTitle = document.Title,
                    Amount = document.Amount,
                    RequesterId = document.RequesterId,
                    RequesterName = await ResolveRequesterNameAsync(document.RequesterId, cancellationToken),
                    CreatedAt = task.CreatedAt
                };
        }

        if (RestoreAgentApprovalId(task.Input) is { } agentApprovalId)
        {
            var view = await _agentApprovals.FindAsync(agentApprovalId, cancellationToken);
            return view is null || !string.Equals(view.Status, "pending", StringComparison.Ordinal)
                ? null
                : new ApprovalTaskDto
                {
                    HumanTaskId = task.Id,
                    TaskType = ErpContractIds.AgentApprovalTaskType,
                    DocumentTitle = view.Title,
                    ToolName = view.ToolName,
                    ToolArguments = view.ToolArguments,
                    AgentApprovalId = view.ApprovalId,
                    AgentSessionId = view.SessionId.ToString("D"),
                    AgentRunId = view.RunId.ToString("D"),
                    AgentRound = view.Round,
                    RequesterId = view.RequesterId,
                    RequesterName = await ResolveRequesterNameAsync(view.RequesterId, cancellationToken),
                    CreatedAt = task.CreatedAt
                };
        }

        var requisitionId = RestoreRequisitionId(task.Input);
        if (requisitionId is null)
        {
            return null;
        }

        if (!HasRole(ErpContractIds.ProcurementManagerRole) &&
            !string.Equals(task.AssigneeUserId, _currentUser.Id, StringComparison.Ordinal)) return null;

        var requisition = await _requisitionRepository.GetQueryable().Include(row => row.Lines)
            .SingleOrDefaultAsync(row => row.Id == requisitionId.Value, cancellationToken);
        if (requisition is null)
        {
            return null;
        }

        var ids = requisition.Lines.Select(l => l.MaterialId).Distinct().ToArray();
        var names = _materials is null ? new Dictionary<Guid, string>() : await _materials.GetQueryable()
            .Where(m => m.TenantId == requisition.TenantId && ids.Contains(m.Id))
            .ToDictionaryAsync(m => m.Id, m => m.Code + " · " + m.Name, cancellationToken);

        return new ApprovalTaskDto
        {
            HumanTaskId = task.Id,
            TaskType = "requisition",
            RequisitionId = requisition.Id,
            RequisitionNumber = requisition.Number,
            Reason = requisition.Notes ?? string.Empty,
            Lines = requisition.Lines.OrderBy(line => line.Position).Select(line => new ApprovalLineDto
            {
                MaterialId = line.MaterialId, MaterialName = names.GetValueOrDefault(line.MaterialId) ?? string.Empty,
                Quantity = line.Quantity, UnitPrice = line.UnitPrice
            }).ToList(),
            Amount = requisition.TotalAmount,
            RequesterId = requisition.RequesterId,
            RequesterName = await ResolveRequesterNameAsync(requisition.RequesterId, cancellationToken),
            CreatedAt = task.CreatedAt
        };
    }

    private async Task<string> ResolveRequesterNameAsync(string requesterId, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(requesterId, out var userId))
        {
            return requesterId;
        }

        var user = await _users.FindIdentityRecordAsync(userId, cancellationToken);
        return user?.UserName ?? requesterId[..Math.Min(8, requesterId.Length)];
    }

    private async Task<OaDocumentView?> LoadOaDocumentAsync(
        string documentType, Guid documentId, CancellationToken cancellationToken)
    {
        if (string.Equals(documentType, ErpContractIds.OaDocumentTypeLeave, StringComparison.Ordinal))
        {
            var leave = await InPalOrmAsync(ct => _oaRepository.GetLeaveRequestAsync(documentId, ct), cancellationToken);
            return leave is null
                ? null
                : new OaDocumentView(
                    leave.RequesterId,
                    $"请假 {LeaveTypeLabel(leave.LeaveType)} {leave.StartDate:yyyy-MM-dd}~{leave.EndDate:yyyy-MM-dd}（{leave.Days:0.#} 天）",
                    leave.Days,
                    leave.Status);
        }

        if (string.Equals(documentType, ErpContractIds.OaDocumentTypeExpense, StringComparison.Ordinal))
        {
            var claim = await InPalOrmAsync(ct => _oaRepository.GetExpenseClaimAsync(documentId, ct), cancellationToken);
            return claim is null
                ? null
                : new OaDocumentView(claim.ClaimantId, $"报销 {claim.Title}", claim.Amount, claim.Status);
        }

        return null;
    }

    private static string LeaveTypeLabel(OaLeaveType leaveType) => leaveType switch
    {
        OaLeaveType.Annual => "年假",
        OaLeaveType.Sick => "病假",
        OaLeaveType.Personal => "事假",
        _ => leaveType.ToString()
    };

    private Task<T> InPalOrmAsync<T>(
        Func<CancellationToken, Task<T>> action, CancellationToken cancellationToken)
        => _unitOfWorkManager.ExecuteAsync(
            action,
            new UnitOfWorkOptions { Provider = OrmProvider.PalORM },
            cancellationToken);

    /// <summary>
    /// The task Input carries the workflow variable bag ({oaDocumentType, oaDocumentId}).
    /// Restore the bag first, then the captured values.
    /// </summary>
    private bool TryRestoreOaDocument(RuntimeStateValue? input, out string documentType, out Guid documentId)
    {
        documentType = string.Empty;
        documentId = Guid.Empty;
        if (input is null || _stateRegistry.Restore(input) is not RuntimeStateBag bag)
        {
            return false;
        }

        if (!bag.Values.TryGetValue("oaDocumentType", out var typeValue)
            || !bag.Values.TryGetValue("oaDocumentId", out var idValue))
        {
            return false;
        }

        if (_stateRegistry.Restore(typeValue) is not string restoredType || string.IsNullOrWhiteSpace(restoredType))
        {
            return false;
        }

        var restoredId = _stateRegistry.Restore(idValue);
        if (restoredId is not Guid id && !(restoredId is string text && Guid.TryParse(text, out id)))
        {
            return false;
        }

        documentType = restoredType;
        documentId = id;
        return true;
    }

    /// <summary>
    /// The task Input carries the workflow variable bag ({requisitionId: Guid}), not the
    /// decision fact; restore the bag first, then the captured Guid value.
    /// </summary>
    private Guid? RestoreRequisitionId(RuntimeStateValue? input)
    {
        if (input is null || _stateRegistry.Restore(input) is not RuntimeStateBag bag)
        {
            return null;
        }

        if (!bag.Values.TryGetValue("requisitionId", out var value))
        {
            return null;
        }

        var restored = _stateRegistry.Restore(value);
        return restored switch
        {
            Guid guid => guid,
            string text when Guid.TryParse(text, out var parsed) => parsed,
            _ => null
        };
    }

    /// <summary>
    /// The task Input carries the workflow variable bag ({agentApprovalId: Guid}); the approval
    /// identity resolves the framework-side approval record through the gateway port.
    /// </summary>
    private Guid? RestoreAgentApprovalId(RuntimeStateValue? input)
    {
        if (input is null || _stateRegistry.Restore(input) is not RuntimeStateBag bag)
        {
            return null;
        }

        if (!bag.Values.TryGetValue("agentApprovalId", out var value))
        {
            return null;
        }

        var restored = _stateRegistry.Restore(value);
        return restored switch
        {
            Guid guid => guid,
            string text when Guid.TryParse(text, out var parsed) => parsed,
            _ => null
        };
    }

    private sealed record OaDocumentView(string RequesterId, string Title, decimal Amount, OaRequestStatus Status);
}
