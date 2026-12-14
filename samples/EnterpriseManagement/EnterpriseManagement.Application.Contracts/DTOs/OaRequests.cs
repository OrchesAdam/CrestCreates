using EnterpriseManagement.Domain.Shared.Enums;

namespace EnterpriseManagement.Application.Contracts.DTOs;

public sealed class CreateOaAnnouncementRequest
{
    public string Title { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
}

public sealed class UpdateOaAnnouncementRequest
{
    public string Title { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
}

public sealed class CreateOaLeaveRequest
{
    public OaLeaveType LeaveType { get; set; } = OaLeaveType.Annual;
    public DateTime StartDate { get; set; }
    public DateTime EndDate { get; set; }
    public decimal Days { get; set; }
    public string Reason { get; set; } = string.Empty;
}

public sealed class CreateOaExpenseClaimRequest
{
    public string Title { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public string? Notes { get; set; }
}
