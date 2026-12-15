using EnterpriseManagement.Domain.Entities;

namespace EnterpriseManagement.Application.Contracts.Interfaces;

/// <summary>
/// OA 有界仓储契约（PalORM）：公告/请假/报销。
/// 调用方负责活动 PalORM 工作单元帧；不暴露 IQueryable。
/// </summary>
public interface IOaRepository
{
    Task<List<OaAnnouncement>> GetAnnouncementsAsync(CancellationToken cancellationToken = default);
    Task<OaAnnouncement?> GetAnnouncementAsync(Guid id, CancellationToken cancellationToken = default);
    Task InsertAnnouncementAsync(OaAnnouncement announcement, CancellationToken cancellationToken = default);
    Task UpdateAnnouncementAsync(OaAnnouncement announcement, CancellationToken cancellationToken = default);
    Task DeleteAnnouncementAsync(OaAnnouncement announcement, CancellationToken cancellationToken = default);

    Task<List<OaLeaveRequest>> GetLeaveRequestsAsync(CancellationToken cancellationToken = default);
    Task<OaLeaveRequest?> GetLeaveRequestAsync(Guid id, CancellationToken cancellationToken = default);
    Task InsertLeaveRequestAsync(OaLeaveRequest leaveRequest, CancellationToken cancellationToken = default);
    Task UpdateLeaveRequestAsync(OaLeaveRequest leaveRequest, CancellationToken cancellationToken = default);

    Task<List<OaExpenseClaim>> GetExpenseClaimsAsync(CancellationToken cancellationToken = default);
    Task<OaExpenseClaim?> GetExpenseClaimAsync(Guid id, CancellationToken cancellationToken = default);
    Task InsertExpenseClaimAsync(OaExpenseClaim claim, CancellationToken cancellationToken = default);
    Task UpdateExpenseClaimAsync(OaExpenseClaim claim, CancellationToken cancellationToken = default);
}
