using CrestCreates.Authorization.Abstractions;
using CrestCreates.Data.Abstractions;
using CrestCreates.Domain.Shared.Attributes;
using CrestCreates.Domain.Shared.Exceptions;
using CrestCreates.MultiTenancy.Abstract;
using EnterpriseManagement.Application.Contracts.DTOs;
using EnterpriseManagement.Application.Contracts.Interfaces;
using EnterpriseManagement.Domain.Entities;
using EnterpriseManagement.Domain.Shared.Permissions;

namespace EnterpriseManagement.Application.Services;

/// <summary>P2.3 OA 公告应用服务：显式 PalORM 工作单元帧（新模块默认路线）。</summary>
[CrestService]
[CapabilityCompatibilityProjection(
    ContractType = typeof(IOaAnnouncementAppService),
    RegistrationMode = HttpProjectionRegistrationMode.ExplicitHost,
    RoutePrefix = "api/oa-announcements",
    CapabilityIdPrefix = "compat.appservice.oa-announcements")]
public class OaAnnouncementAppService : IOaAnnouncementAppService
{
    private readonly IOaRepository _repository;
    private readonly IUnitOfWorkManager _unitOfWorkManager;
    private readonly IPermissionChecker _permissionChecker;
    private readonly ICurrentTenant _currentTenant;
    private readonly ICurrentUser _currentUser;

    public OaAnnouncementAppService(
        IOaRepository repository,
        IUnitOfWorkManager unitOfWorkManager,
        IPermissionChecker permissionChecker,
        ICurrentTenant currentTenant,
        ICurrentUser currentUser)
    {
        _repository = repository;
        _unitOfWorkManager = unitOfWorkManager;
        _permissionChecker = permissionChecker;
        _currentTenant = currentTenant;
        _currentUser = currentUser;
    }

    public async Task<IReadOnlyList<OaAnnouncementDto>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        await _permissionChecker.CheckAsync(OaPermissions.Announcements.Search);
        var announcements = await InPalOrmAsync(ct => _repository.GetAnnouncementsAsync(ct), cancellationToken);
        return announcements
            .OrderByDescending(announcement => announcement.CreationTime)
            .Select(MapToDto)
            .ToList();
    }

    public async Task<OaAnnouncementDto?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await _permissionChecker.CheckAsync(OaPermissions.Announcements.Get);
        var announcement = await InPalOrmAsync(ct => _repository.GetAnnouncementAsync(id, ct), cancellationToken);
        return announcement is null ? throw new CrestEntityNotFoundException(nameof(OaAnnouncement), id) : MapToDto(announcement);
    }

    public async Task<OaAnnouncementDto> CreateAsync(
        CreateOaAnnouncementRequest input, CancellationToken cancellationToken = default)
    {
        await _permissionChecker.CheckAsync(OaPermissions.Announcements.Create);
        var tenantId = _currentTenant.Id
            ?? throw new InvalidOperationException("A tenant context is required to create OA announcements.");
        var announcement = new OaAnnouncement(
            Guid.NewGuid(), tenantId, input.Title, input.Content, _currentUser.OrganizationId, _currentUser.Id);
        await InPalOrmAsync(
            async ct =>
            {
                await _repository.InsertAnnouncementAsync(announcement, ct);
                return true;
            },
            cancellationToken);
        return MapToDto(announcement);
    }

    public async Task<OaAnnouncementDto> UpdateAsync(
        Guid id, UpdateOaAnnouncementRequest input, CancellationToken cancellationToken = default)
    {
        await _permissionChecker.CheckAsync(OaPermissions.Announcements.Update);
        var announcement = await InPalOrmAsync(
            async ct =>
            {
                var loaded = await _repository.GetAnnouncementAsync(id, ct)
                    ?? throw new CrestEntityNotFoundException(nameof(OaAnnouncement), id);
                loaded.Update(input.Title, input.Content, _currentUser.Id);
                await _repository.UpdateAnnouncementAsync(loaded, ct);
                return loaded;
            },
            cancellationToken);
        return MapToDto(announcement);
    }

    public async Task DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await _permissionChecker.CheckAsync(OaPermissions.Announcements.Delete);
        await InPalOrmAsync(
            async ct =>
            {
                var loaded = await _repository.GetAnnouncementAsync(id, ct)
                    ?? throw new CrestEntityNotFoundException(nameof(OaAnnouncement), id);
                loaded.EnsureDeletable();
                await _repository.DeleteAnnouncementAsync(loaded, ct);
                return true;
            },
            cancellationToken);
    }

    public async Task<OaAnnouncementDto> PublishAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await _permissionChecker.CheckAsync(OaPermissions.Announcements.Publish);
        var announcement = await TransitionAsync(id, loaded => loaded.Publish(_currentUser.Id, _currentUser.Id), cancellationToken);
        return MapToDto(announcement);
    }

    public async Task<OaAnnouncementDto> WithdrawAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await _permissionChecker.CheckAsync(OaPermissions.Announcements.Withdraw);
        var announcement = await TransitionAsync(id, loaded => loaded.Withdraw(_currentUser.Id), cancellationToken);
        return MapToDto(announcement);
    }

    private Task<OaAnnouncement> TransitionAsync(
        Guid id, Action<OaAnnouncement> transition, CancellationToken cancellationToken)
        => InPalOrmAsync(
            async ct =>
            {
                var loaded = await _repository.GetAnnouncementAsync(id, ct)
                    ?? throw new CrestEntityNotFoundException(nameof(OaAnnouncement), id);
                transition(loaded);
                await _repository.UpdateAnnouncementAsync(loaded, ct);
                return loaded;
            },
            cancellationToken);

    private Task<T> InPalOrmAsync<T>(
        Func<CancellationToken, Task<T>> action, CancellationToken cancellationToken)
        => _unitOfWorkManager.ExecuteAsync(
            action,
            new UnitOfWorkOptions { Provider = OrmProvider.PalORM },
            cancellationToken);

    private static OaAnnouncementDto MapToDto(OaAnnouncement announcement) => new()
    {
        Id = announcement.Id,
        TenantId = announcement.TenantId,
        Title = announcement.Title,
        Content = announcement.Content,
        PublisherId = announcement.PublisherId,
        PublishedAt = announcement.PublishedAt,
        Status = announcement.Status,
        OrganizationId = announcement.OrganizationId,
        CreationTime = announcement.CreationTime,
        CreatorId = announcement.CreatorId,
        LastModificationTime = announcement.LastModificationTime,
        LastModifierId = announcement.LastModifierId,
        ConcurrencyStamp = announcement.ConcurrencyStamp
    };
}
