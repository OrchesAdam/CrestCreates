using CrestCreates.Authorization.Abstractions;
using CrestCreates.Data.PalORM.Repositories;
using CrestCreates.Data.PalORM.UnitOfWork;
using CrestCreates.Domain.DataFilter;
using CrestCreates.MultiTenancy.Abstract;
using EnterpriseManagement.Application.Contracts.Interfaces;
using EnterpriseManagement.Domain.Entities;
using PalORM.PostgreSql;

namespace EnterpriseManagement.Persistence.PalORM;

/// <summary>OA 聚合的 PalORM 适配：公告/请假/报销共享调用方持有的工作单元帧。</summary>
public sealed class OaStore : IOaRepository
{
    private readonly PalOrmRepository<OaAnnouncement, Guid, PostgreSqlProvider> _announcements;
    private readonly PalOrmRepository<OaLeaveRequest, Guid, PostgreSqlProvider> _leaveRequests;
    private readonly PalOrmRepository<OaExpenseClaim, Guid, PostgreSqlProvider> _expenseClaims;

    public OaStore(
        PalOrmUnitOfWork<PostgreSqlProvider> unitOfWork,
        ICurrentTenant currentTenant,
        ICurrentUser currentUser,
        DataFilterState dataFilterState)
    {
        _announcements = new PalOrmRepository<OaAnnouncement, Guid, PostgreSqlProvider>(
            unitOfWork, currentTenant, currentUser, currentUserProvider: null, dataFilterState);
        _leaveRequests = new PalOrmRepository<OaLeaveRequest, Guid, PostgreSqlProvider>(
            unitOfWork, currentTenant, currentUser, currentUserProvider: null, dataFilterState);
        _expenseClaims = new PalOrmRepository<OaExpenseClaim, Guid, PostgreSqlProvider>(
            unitOfWork, currentTenant, currentUser, currentUserProvider: null, dataFilterState);
    }

    public Task<List<OaAnnouncement>> GetAnnouncementsAsync(CancellationToken cancellationToken = default)
        => _announcements.GetListAsync(cancellationToken);

    public Task<OaAnnouncement?> GetAnnouncementAsync(Guid id, CancellationToken cancellationToken = default)
        => _announcements.GetAsync(id, cancellationToken);

    public async Task InsertAnnouncementAsync(OaAnnouncement announcement, CancellationToken cancellationToken = default)
        => await _announcements.InsertAsync(announcement, cancellationToken).ConfigureAwait(false);

    public async Task UpdateAnnouncementAsync(OaAnnouncement announcement, CancellationToken cancellationToken = default)
        => await _announcements.UpdateAsync(announcement, cancellationToken).ConfigureAwait(false);

    public async Task DeleteAnnouncementAsync(OaAnnouncement announcement, CancellationToken cancellationToken = default)
        => await _announcements.DeleteAsync(announcement, cancellationToken).ConfigureAwait(false);

    public Task<List<OaLeaveRequest>> GetLeaveRequestsAsync(CancellationToken cancellationToken = default)
        => _leaveRequests.GetListAsync(cancellationToken);

    public Task<OaLeaveRequest?> GetLeaveRequestAsync(Guid id, CancellationToken cancellationToken = default)
        => _leaveRequests.GetAsync(id, cancellationToken);

    public async Task InsertLeaveRequestAsync(OaLeaveRequest leaveRequest, CancellationToken cancellationToken = default)
        => await _leaveRequests.InsertAsync(leaveRequest, cancellationToken).ConfigureAwait(false);

    public async Task UpdateLeaveRequestAsync(OaLeaveRequest leaveRequest, CancellationToken cancellationToken = default)
        => await _leaveRequests.UpdateAsync(leaveRequest, cancellationToken).ConfigureAwait(false);

    public Task<List<OaExpenseClaim>> GetExpenseClaimsAsync(CancellationToken cancellationToken = default)
        => _expenseClaims.GetListAsync(cancellationToken);

    public Task<OaExpenseClaim?> GetExpenseClaimAsync(Guid id, CancellationToken cancellationToken = default)
        => _expenseClaims.GetAsync(id, cancellationToken);

    public async Task InsertExpenseClaimAsync(OaExpenseClaim claim, CancellationToken cancellationToken = default)
        => await _expenseClaims.InsertAsync(claim, cancellationToken).ConfigureAwait(false);

    public async Task UpdateExpenseClaimAsync(OaExpenseClaim claim, CancellationToken cancellationToken = default)
        => await _expenseClaims.UpdateAsync(claim, cancellationToken).ConfigureAwait(false);
}
