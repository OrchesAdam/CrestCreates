using CrestCreates.Data.Abstractions;
using CrestCreates.MultiTenancy.Abstract;
using EnterpriseManagement.Application.Contracts.Interfaces;
using EnterpriseManagement.Domain.Entities;
using EnterpriseManagement.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using PalORM;

namespace EnterpriseManagement.Web.Modules;

/// <summary>
/// P2.3 OA 演示种子：主租户幂等写入一条已发布公告与一条草稿公告，
/// 供 OA 页面直接演示；请假/报销由用户在使用中创建。
/// </summary>
public sealed class OaDemoDataSeeder
{
    private readonly EnterpriseManagementDbContext _dbContext;
    private readonly IConfiguration _configuration;
    private readonly ICurrentTenant _currentTenant;
    private readonly IOaRepository _oa;
    private readonly IUnitOfWorkManager _unitOfWorkManager;
    private readonly ILogger<OaDemoDataSeeder> _logger;

    public OaDemoDataSeeder(
        EnterpriseManagementDbContext dbContext,
        IConfiguration configuration,
        ICurrentTenant currentTenant,
        IOaRepository oa,
        IUnitOfWorkManager unitOfWorkManager,
        ILogger<OaDemoDataSeeder> logger)
    {
        _dbContext = dbContext;
        _configuration = configuration;
        _currentTenant = currentTenant;
        _oa = oa;
        _unitOfWorkManager = unitOfWorkManager;
        _logger = logger;
    }

    public async Task SeedAsync(CancellationToken cancellationToken = default)
    {
        var tenantName = _configuration["SeedIdentity:TenantId"] ?? "host";
        var tenant = await _dbContext.Tenants
            .SingleOrDefaultAsync(candidate => candidate.Name == tenantName, cancellationToken);
        if (tenant is null)
        {
            _logger.LogWarning("OA demo seed skipped: primary tenant '{TenantName}' is not available.", tenantName);
            return;
        }

        _currentTenant.SetTenantId(tenant.Id.ToString());
        var tenantId = tenant.Id.ToString();
        var adminName = _configuration["SeedIdentity:UserName"] ?? "admin";
        var publisher = await _dbContext.Users
            .AsNoTracking()
            .SingleOrDefaultAsync(
                user => user.UserName == adminName && user.TenantId == tenantId, cancellationToken);
        var publisherId = publisher?.Id.ToString();

        await _unitOfWorkManager.ExecuteAsync(
            async token =>
            {
                var announcements = await _oa.GetAnnouncementsAsync(token);

                if (!announcements.Any(item => item.Title == "关于 2026 年度盘点安排的通知"))
                {
                    var published = new OaAnnouncement(
                        Guid.NewGuid(), tenantId, "关于 2026 年度盘点安排的通知",
                        "请各仓储部门于 12 月 25 日前完成年度盘点，盘点结果统一在 OA 报销与审批中心提报。",
                        organizationId: null, creatorId: publisherId);
                    published.Publish(publisherId, publisherId);
                    await _oa.InsertAnnouncementAsync(published, token);
                }

                if (!announcements.Any(item => item.Title == "OA 办公模块试运行公告"))
                {
                    var draft = new OaAnnouncement(
                        Guid.NewGuid(), tenantId, "OA 办公模块试运行公告",
                        "OA 公告、请假、报销模块进入试运行，审批意见通过审批中心提交。",
                        organizationId: null, creatorId: publisherId);
                    await _oa.InsertAnnouncementAsync(draft, token);
                }

                return true;
            },
            new UnitOfWorkOptions { Provider = OrmProvider.PalORM },
            cancellationToken);
    }
}
