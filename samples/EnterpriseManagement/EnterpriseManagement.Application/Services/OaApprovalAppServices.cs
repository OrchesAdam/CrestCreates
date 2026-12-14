using CrestCreates.Authorization.Abstractions;
using CrestCreates.Data.Abstractions;
using CrestCreates.Domain.Shared.Attributes;
using CrestCreates.Domain.Shared.Exceptions;
using CrestCreates.MultiTenancy.Abstract;
using EnterpriseManagement.Application.Approval;
using EnterpriseManagement.Application.Contracts.DTOs;
using EnterpriseManagement.Application.Contracts.Interfaces;
using EnterpriseManagement.Domain.Entities;
using EnterpriseManagement.Domain.Shared.Constants;
using EnterpriseManagement.Domain.Shared.Enums;
using EnterpriseManagement.Domain.Shared.Permissions;

namespace EnterpriseManagement.Application.Services;

/// <summary>
/// P2.3 OA 请假应用服务：草稿创建后提交即启动通用审批工作流（HumanTask 由审批中心承载），
/// 决策经 Outbox 消费者异步回写。
/// </summary>
[CrestService]
[CapabilityCompatibilityProjection(
    ContractType = typeof(IOaLeaveRequestAppService),
    RegistrationMode = HttpProjectionRegistrationMode.ExplicitHost,
    RoutePrefix = "api/oa-leave-requests",
    CapabilityIdPrefix = "compat.appservice.oa-leave-requests")]
public class OaLeaveRequestAppService : IOaLeaveRequestAppService
{
    private readonly IOaRepository _repository;
    private readonly IUnitOfWorkManager _unitOfWorkManager;
    private readonly IPermissionChecker _permissionChecker;
    private readonly ICurrentTenant _currentTenant;
    private readonly ICurrentUser _currentUser;
    private readonly OaApprovalOrchestrator _approvalOrchestrator;

    public OaLeaveRequestAppService(
        IOaRepository repository,
        IUnitOfWorkManager unitOfWorkManager,
        IPermissionChecker permissionChecker,
        ICurrentTenant currentTenant,
        ICurrentUser currentUser,
        OaApprovalOrchestrator approvalOrchestrator)
    {
        _repository = repository;
        _unitOfWorkManager = unitOfWorkManager;
        _permissionChecker = permissionChecker;
        _currentTenant = currentTenant;
        _currentUser = currentUser;
        _approvalOrchestrator = approvalOrchestrator;
    }

    public async Task<IReadOnlyList<OaLeaveRequestDto>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        await _permissionChecker.CheckAsync(OaPermissions.LeaveRequests.Search);
        var requests = await InPalOrmAsync(ct => _repository.GetLeaveRequestsAsync(ct), cancellationToken);
        return requests
            .OrderByDescending(request => request.CreationTime)
            .Select(MapToDto)
            .ToList();
    }

    public async Task<OaLeaveRequestDto?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await _permissionChecker.CheckAsync(OaPermissions.LeaveRequests.Get);
        var request = await InPalOrmAsync(ct => _repository.GetLeaveRequestAsync(id, ct), cancellationToken);
        return request is null ? throw new CrestEntityNotFoundException(nameof(OaLeaveRequest), id) : MapToDto(request);
    }

    public async Task<OaLeaveRequestDto> CreateAsync(
        CreateOaLeaveRequest input, CancellationToken cancellationToken = default)
    {
        await _permissionChecker.CheckAsync(OaPermissions.LeaveRequests.Create);
        var tenantId = RequireTenantId();
        var request = new OaLeaveRequest(
            Guid.NewGuid(), tenantId, _currentUser.Id, input.LeaveType, input.StartDate, input.EndDate,
            input.Days, input.Reason, _currentUser.OrganizationId, _currentUser.Id);
        await InPalOrmAsync(
            async ct =>
            {
                await _repository.InsertLeaveRequestAsync(request, ct);
                return true;
            },
            cancellationToken);
        return MapToDto(request);
    }

    public async Task<OaLeaveRequestDto> SubmitAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await _permissionChecker.CheckAsync(OaPermissions.LeaveRequests.Submit);
        var tenantId = RequireTenantId();

        var current = await InPalOrmAsync(ct => _repository.GetLeaveRequestAsync(id, ct), cancellationToken)
                      ?? throw new CrestEntityNotFoundException(nameof(OaLeaveRequest), id);
        if (current.Status != OaRequestStatus.Draft)
            throw new InvalidOperationException($"请假单当前状态 '{current.Status}' 不可提交。");

        var lease = await _approvalOrchestrator.StartAsync(
            ErpContractIds.OaDocumentTypeLeave, id, tenantId, cancellationToken);

        try
        {
            var submitted = await InPalOrmAsync(
                async ct =>
                {
                    var loaded = await _repository.GetLeaveRequestAsync(id, ct)
                        ?? throw new CrestEntityNotFoundException(nameof(OaLeaveRequest), id);
                    loaded.MarkPendingApproval(_currentUser.Id);
                    await _repository.UpdateLeaveRequestAsync(loaded, ct);
                    return loaded;
                },
                cancellationToken);
            return MapToDto(submitted);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // The workflow already suspended on a HumanTask; compensate so no orphan task remains.
            await _approvalOrchestrator.AbortAsync(
                lease, "OA leave request correlation persistence failed.", CancellationToken.None);
            throw;
        }
    }

    private string RequireTenantId()
        => _currentTenant.Id
           ?? throw new InvalidOperationException("A tenant context is required for OA leave requests.");

    private Task<T> InPalOrmAsync<T>(
        Func<CancellationToken, Task<T>> action, CancellationToken cancellationToken)
        => _unitOfWorkManager.ExecuteAsync(
            action,
            new UnitOfWorkOptions { Provider = OrmProvider.PalORM },
            cancellationToken);

    internal static OaLeaveRequestDto MapToDto(OaLeaveRequest request) => new()
    {
        Id = request.Id,
        TenantId = request.TenantId,
        RequesterId = request.RequesterId,
        LeaveType = request.LeaveType,
        StartDate = request.StartDate,
        EndDate = request.EndDate,
        Days = request.Days,
        Reason = request.Reason,
        Status = request.Status,
        ApproverId = request.ApproverId,
        DecisionComment = request.DecisionComment,
        DecidedAt = request.DecidedAt,
        OrganizationId = request.OrganizationId,
        CreationTime = request.CreationTime,
        CreatorId = request.CreatorId,
        LastModificationTime = request.LastModificationTime,
        LastModifierId = request.LastModifierId,
        ConcurrencyStamp = request.ConcurrencyStamp
    };
}

/// <summary>P2.3 OA 报销应用服务：与请假共用通用审批工作流。</summary>
[CrestService]
[CapabilityCompatibilityProjection(
    ContractType = typeof(IOaExpenseClaimAppService),
    RegistrationMode = HttpProjectionRegistrationMode.ExplicitHost,
    RoutePrefix = "api/oa-expenses",
    CapabilityIdPrefix = "compat.appservice.oa-expenses")]
public class OaExpenseClaimAppService : IOaExpenseClaimAppService
{
    private readonly IOaRepository _repository;
    private readonly IUnitOfWorkManager _unitOfWorkManager;
    private readonly IPermissionChecker _permissionChecker;
    private readonly ICurrentTenant _currentTenant;
    private readonly ICurrentUser _currentUser;
    private readonly OaApprovalOrchestrator _approvalOrchestrator;

    public OaExpenseClaimAppService(
        IOaRepository repository,
        IUnitOfWorkManager unitOfWorkManager,
        IPermissionChecker permissionChecker,
        ICurrentTenant currentTenant,
        ICurrentUser currentUser,
        OaApprovalOrchestrator approvalOrchestrator)
    {
        _repository = repository;
        _unitOfWorkManager = unitOfWorkManager;
        _permissionChecker = permissionChecker;
        _currentTenant = currentTenant;
        _currentUser = currentUser;
        _approvalOrchestrator = approvalOrchestrator;
    }

    public async Task<IReadOnlyList<OaExpenseClaimDto>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        await _permissionChecker.CheckAsync(OaPermissions.ExpenseClaims.Search);
        var claims = await InPalOrmAsync(ct => _repository.GetExpenseClaimsAsync(ct), cancellationToken);
        return claims
            .OrderByDescending(claim => claim.CreationTime)
            .Select(MapToDto)
            .ToList();
    }

    public async Task<OaExpenseClaimDto?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await _permissionChecker.CheckAsync(OaPermissions.ExpenseClaims.Get);
        var claim = await InPalOrmAsync(ct => _repository.GetExpenseClaimAsync(id, ct), cancellationToken);
        return claim is null ? throw new CrestEntityNotFoundException(nameof(OaExpenseClaim), id) : MapToDto(claim);
    }

    public async Task<OaExpenseClaimDto> CreateAsync(
        CreateOaExpenseClaimRequest input, CancellationToken cancellationToken = default)
    {
        await _permissionChecker.CheckAsync(OaPermissions.ExpenseClaims.Create);
        var tenantId = RequireTenantId();
        var claim = new OaExpenseClaim(
            Guid.NewGuid(), tenantId, _currentUser.Id, input.Title, input.Amount, input.Notes,
            _currentUser.OrganizationId, _currentUser.Id);
        await InPalOrmAsync(
            async ct =>
            {
                await _repository.InsertExpenseClaimAsync(claim, ct);
                return true;
            },
            cancellationToken);
        return MapToDto(claim);
    }

    public async Task<OaExpenseClaimDto> SubmitAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await _permissionChecker.CheckAsync(OaPermissions.ExpenseClaims.Submit);
        var tenantId = RequireTenantId();

        var current = await InPalOrmAsync(ct => _repository.GetExpenseClaimAsync(id, ct), cancellationToken)
                      ?? throw new CrestEntityNotFoundException(nameof(OaExpenseClaim), id);
        if (current.Status != OaRequestStatus.Draft)
            throw new InvalidOperationException($"报销单当前状态 '{current.Status}' 不可提交。");

        var lease = await _approvalOrchestrator.StartAsync(
            ErpContractIds.OaDocumentTypeExpense, id, tenantId, cancellationToken);

        try
        {
            var submitted = await InPalOrmAsync(
                async ct =>
                {
                    var loaded = await _repository.GetExpenseClaimAsync(id, ct)
                        ?? throw new CrestEntityNotFoundException(nameof(OaExpenseClaim), id);
                    loaded.MarkPendingApproval(_currentUser.Id);
                    await _repository.UpdateExpenseClaimAsync(loaded, ct);
                    return loaded;
                },
                cancellationToken);
            return MapToDto(submitted);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            await _approvalOrchestrator.AbortAsync(
                lease, "OA expense claim correlation persistence failed.", CancellationToken.None);
            throw;
        }
    }

    private string RequireTenantId()
        => _currentTenant.Id
           ?? throw new InvalidOperationException("A tenant context is required for OA expense claims.");

    private Task<T> InPalOrmAsync<T>(
        Func<CancellationToken, Task<T>> action, CancellationToken cancellationToken)
        => _unitOfWorkManager.ExecuteAsync(
            action,
            new UnitOfWorkOptions { Provider = OrmProvider.PalORM },
            cancellationToken);

    internal static OaExpenseClaimDto MapToDto(OaExpenseClaim claim) => new()
    {
        Id = claim.Id,
        TenantId = claim.TenantId,
        ClaimantId = claim.ClaimantId,
        Title = claim.Title,
        Amount = claim.Amount,
        Notes = claim.Notes,
        Status = claim.Status,
        ApproverId = claim.ApproverId,
        DecisionComment = claim.DecisionComment,
        DecidedAt = claim.DecidedAt,
        OrganizationId = claim.OrganizationId,
        CreationTime = claim.CreationTime,
        CreatorId = claim.CreatorId,
        LastModificationTime = claim.LastModificationTime,
        LastModifierId = claim.LastModifierId,
        ConcurrencyStamp = claim.ConcurrencyStamp
    };
}
