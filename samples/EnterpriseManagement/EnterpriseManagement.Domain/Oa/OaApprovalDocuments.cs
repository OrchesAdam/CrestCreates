using CrestCreates.Domain.Entities;
using CrestCreates.Domain.Shared.Attributes;
using EnterpriseManagement.Domain.Shared.Enums;

namespace EnterpriseManagement.Domain.Entities;

/// <summary>
/// OA 请假单：Draft→PendingApproval（提交即启动通用审批工作流）→Approved|Rejected（决策消费者回写）。
/// </summary>
[Entity]
public sealed class OaLeaveRequest : MustHaveTenantOrganizationEntity<Guid>
{
    public string RequesterId { get; private set; } = string.Empty;
    public OaLeaveType LeaveType { get; private set; } = OaLeaveType.Annual;
    public DateTime StartDate { get; private set; }
    public DateTime EndDate { get; private set; }
    public decimal Days { get; private set; }
    public string Reason { get; private set; } = string.Empty;
    public OaRequestStatus Status { get; private set; } = OaRequestStatus.Draft;
    public string? ApproverId { get; private set; }
    public string? DecisionComment { get; private set; }
    public DateTime? DecidedAt { get; private set; }

    private OaLeaveRequest() { }

    public OaLeaveRequest(
        Guid id,
        string tenantId,
        string requesterId,
        OaLeaveType leaveType,
        DateTime startDate,
        DateTime endDate,
        decimal days,
        string reason,
        Guid? organizationId,
        string? creatorId)
    {
        Id = id;
        TenantId = CrmLead.Require(tenantId, nameof(tenantId), 100);
        RequesterId = CrmLead.Require(requesterId, nameof(requesterId), 64);
        LeaveType = leaveType;
        ValidatePeriod(startDate, endDate, days);
        StartDate = startDate;
        EndDate = endDate;
        Days = days;
        Reason = CrmLead.Require(reason, nameof(reason), 1000);
        OrganizationId = organizationId;
        CreatorId = Guid.TryParse(creatorId, out var parsed) ? parsed : null;
        CreationTime = DateTime.UtcNow;
        Status = OaRequestStatus.Draft;
    }

    [EntityMaterializer]
    public static OaLeaveRequest Rehydrate(
        Guid id,
        string tenantId,
        string requesterId,
        OaLeaveType leaveType,
        DateTime startDate,
        DateTime endDate,
        decimal days,
        string reason,
        OaRequestStatus status,
        string? approverId,
        string? decisionComment,
        DateTime? decidedAt,
        Guid? organizationId,
        string concurrencyStamp,
        DateTime creationTime,
        DateTime? lastModificationTime,
        Guid? creatorId,
        Guid? lastModifierId)
    {
        return new OaLeaveRequest
        {
            Id = id,
            TenantId = tenantId,
            RequesterId = requesterId,
            LeaveType = leaveType,
            StartDate = startDate,
            EndDate = endDate,
            Days = days,
            Reason = reason,
            Status = status,
            ApproverId = approverId,
            DecisionComment = decisionComment,
            DecidedAt = decidedAt,
            OrganizationId = organizationId,
            ConcurrencyStamp = concurrencyStamp,
            CreationTime = creationTime,
            LastModificationTime = lastModificationTime,
            CreatorId = creatorId,
            LastModifierId = lastModifierId
        };
    }

    public void MarkPendingApproval(string? modifierId)
    {
        if (Status != OaRequestStatus.Draft)
            throw Invalid($"Leave request '{Id}' cannot submit from status '{Status}'.");
        Status = OaRequestStatus.PendingApproval;
        Touch(modifierId);
    }

    public void Approve(string approverId, string comment, string? modifierId)
    {
        EnsurePending();
        ApplyDecision(approverId, comment, modifierId);
        Status = OaRequestStatus.Approved;
    }

    public void Reject(string approverId, string comment, string? modifierId)
    {
        EnsurePending();
        ApplyDecision(approverId, comment, modifierId);
        Status = OaRequestStatus.Rejected;
    }

    private void EnsurePending()
    {
        if (Status != OaRequestStatus.PendingApproval)
            throw Invalid($"Leave request '{Id}' has no pending approval (status '{Status}').");
    }

    private void ApplyDecision(string approverId, string comment, string? modifierId)
    {
        ApproverId = CrmLead.Require(approverId, nameof(approverId), 64);
        DecisionComment = CrmLead.Trimmed(comment, 1000);
        DecidedAt = DateTime.UtcNow;
        Touch(modifierId);
    }

    private void Touch(string? modifierId)
    {
        LastModificationTime = DateTime.UtcNow;
        LastModifierId = Guid.TryParse(modifierId, out var parsed) ? parsed : null;
    }

    private static void ValidatePeriod(DateTime startDate, DateTime endDate, decimal days)
    {
        if (endDate < startDate)
            throw new ArgumentException("EndDate cannot be earlier than StartDate.", nameof(endDate));
        if (days <= 0m || days > 365m)
            throw new ArgumentException("Days must be between 0 and 365.", nameof(days));
    }

    private static InvalidOperationException Invalid(string message) => new(message);
}

/// <summary>
/// OA 报销单：Draft→PendingApproval（提交即启动通用审批工作流）→Approved|Rejected（决策消费者回写）。
/// </summary>
[Entity]
public sealed class OaExpenseClaim : MustHaveTenantOrganizationEntity<Guid>
{
    public string ClaimantId { get; private set; } = string.Empty;
    public string Title { get; private set; } = string.Empty;
    public decimal Amount { get; private set; }
    public string? Notes { get; private set; }
    public OaRequestStatus Status { get; private set; } = OaRequestStatus.Draft;
    public string? ApproverId { get; private set; }
    public string? DecisionComment { get; private set; }
    public DateTime? DecidedAt { get; private set; }

    private OaExpenseClaim() { }

    public OaExpenseClaim(
        Guid id,
        string tenantId,
        string claimantId,
        string title,
        decimal amount,
        string? notes,
        Guid? organizationId,
        string? creatorId)
    {
        Id = id;
        TenantId = CrmLead.Require(tenantId, nameof(tenantId), 100);
        ClaimantId = CrmLead.Require(claimantId, nameof(claimantId), 64);
        Title = CrmLead.Require(title, nameof(title), 200);
        if (amount <= 0m)
            throw new ArgumentException("Amount must be greater than zero.", nameof(amount));
        Amount = amount;
        Notes = CrmLead.Trimmed(notes, 1000);
        OrganizationId = organizationId;
        CreatorId = Guid.TryParse(creatorId, out var parsed) ? parsed : null;
        CreationTime = DateTime.UtcNow;
        Status = OaRequestStatus.Draft;
    }

    [EntityMaterializer]
    public static OaExpenseClaim Rehydrate(
        Guid id,
        string tenantId,
        string claimantId,
        string title,
        decimal amount,
        string? notes,
        OaRequestStatus status,
        string? approverId,
        string? decisionComment,
        DateTime? decidedAt,
        Guid? organizationId,
        string concurrencyStamp,
        DateTime creationTime,
        DateTime? lastModificationTime,
        Guid? creatorId,
        Guid? lastModifierId)
    {
        return new OaExpenseClaim
        {
            Id = id,
            TenantId = tenantId,
            ClaimantId = claimantId,
            Title = title,
            Amount = amount,
            Notes = notes,
            Status = status,
            ApproverId = approverId,
            DecisionComment = decisionComment,
            DecidedAt = decidedAt,
            OrganizationId = organizationId,
            ConcurrencyStamp = concurrencyStamp,
            CreationTime = creationTime,
            LastModificationTime = lastModificationTime,
            CreatorId = creatorId,
            LastModifierId = lastModifierId
        };
    }

    public void MarkPendingApproval(string? modifierId)
    {
        if (Status != OaRequestStatus.Draft)
            throw Invalid($"Expense claim '{Id}' cannot submit from status '{Status}'.");
        Status = OaRequestStatus.PendingApproval;
        Touch(modifierId);
    }

    public void Approve(string approverId, string comment, string? modifierId)
    {
        EnsurePending();
        ApplyDecision(approverId, comment, modifierId);
        Status = OaRequestStatus.Approved;
    }

    public void Reject(string approverId, string comment, string? modifierId)
    {
        EnsurePending();
        ApplyDecision(approverId, comment, modifierId);
        Status = OaRequestStatus.Rejected;
    }

    private void EnsurePending()
    {
        if (Status != OaRequestStatus.PendingApproval)
            throw Invalid($"Expense claim '{Id}' has no pending approval (status '{Status}').");
    }

    private void ApplyDecision(string approverId, string comment, string? modifierId)
    {
        ApproverId = CrmLead.Require(approverId, nameof(approverId), 64);
        DecisionComment = CrmLead.Trimmed(comment, 1000);
        DecidedAt = DateTime.UtcNow;
        Touch(modifierId);
    }

    private void Touch(string? modifierId)
    {
        LastModificationTime = DateTime.UtcNow;
        LastModifierId = Guid.TryParse(modifierId, out var parsed) ? parsed : null;
    }

    private static InvalidOperationException Invalid(string message) => new(message);
}
