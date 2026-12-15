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
/// P2.2：CRM 演示种子——主租户幂等写入线索/商机/报价（客户 CUS-001 存在时挂接），
/// 供销售漏斗页与客户 360 直接演示；负责人取配置的管理员账号。
/// </summary>
public sealed class CrmDemoDataSeeder
{
    private readonly EnterpriseManagementDbContext _dbContext;
    private readonly IConfiguration _configuration;
    private readonly ICurrentTenant _currentTenant;
    private readonly ICrmRepository _crm;
    private readonly IUnitOfWorkManager _unitOfWorkManager;
    private readonly ILogger<CrmDemoDataSeeder> _logger;

    public CrmDemoDataSeeder(
        EnterpriseManagementDbContext dbContext,
        IConfiguration configuration,
        ICurrentTenant currentTenant,
        ICrmRepository crm,
        IUnitOfWorkManager unitOfWorkManager,
        ILogger<CrmDemoDataSeeder> logger)
    {
        _dbContext = dbContext;
        _configuration = configuration;
        _currentTenant = currentTenant;
        _crm = crm;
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
            _logger.LogWarning("CRM demo seed skipped: primary tenant '{TenantName}' is not available.", tenantName);
            return;
        }

        _currentTenant.SetTenantId(tenant.Id.ToString());
        var tenantId = tenant.Id.ToString();
        var adminName = _configuration["SeedIdentity:UserName"] ?? "admin";
        var owner = await _dbContext.Users
            .AsNoTracking()
            .SingleOrDefaultAsync(
                user => user.UserName == adminName && user.TenantId == tenantId, cancellationToken);
        var ownerUserId = owner?.Id.ToString();
        var customer = await _dbContext.Customers
            .AsNoTracking()
            .SingleOrDefaultAsync(
                candidate => candidate.Code == "CUS-001" && candidate.TenantId == tenant.Id, cancellationToken);

        await _unitOfWorkManager.ExecuteAsync(
            async token =>
            {
                var leads = await _crm.GetLeadsAsync(token);
                if (!leads.Any(lead => lead.Code == "CRM-LD-0001"))
                {
                    await _crm.InsertLeadAsync(new CrmLead(
                        Guid.NewGuid(), tenantId, "CRM-LD-0001", "华东装备采购线索", "展会", "王工", "13800000001",
                        ownerUserId, organizationId: null, creatorId: null), token);
                }

                if (!leads.Any(lead => lead.Code == "CRM-LD-0002"))
                {
                    var qualified = new CrmLead(
                        Guid.NewGuid(), tenantId, "CRM-LD-0002", "华南自动化改造线索", "官网", "李经理", null,
                        ownerUserId, organizationId: null, creatorId: null);
                    qualified.Qualify(null);
                    await _crm.InsertLeadAsync(qualified, token);
                }

                if (customer is null)
                    return true;

                var opportunities = await _crm.GetOpportunitiesAsync(token);
                var seededOpportunity = opportunities.FirstOrDefault(opportunity => opportunity.Code == "CRM-OPP-0001");
                if (seededOpportunity is null)
                {
                    var sourceLead = (await _crm.GetLeadsAsync(token))
                        .FirstOrDefault(lead => lead.Code == "CRM-LD-0002");
                    seededOpportunity = new CrmOpportunity(
                        Guid.NewGuid(), tenantId, "CRM-OPP-0001", "CUS-001 产线自动化改造",
                        customer.Id, sourceLead?.Id, estimatedAmount: 120000m, ownerUserId,
                        organizationId: null, creatorId: null);
                    await _crm.InsertOpportunityAsync(seededOpportunity, token);
                }

                var quotes = await _crm.GetQuotesAsync(token);
                if (!quotes.Any(quote => quote.QuoteNumber == "CRM-QT-0001"))
                {
                    await _crm.InsertQuoteAsync(new CrmQuote(
                        Guid.NewGuid(), tenantId, "CRM-QT-0001", seededOpportunity.Id, amount: 120000m,
                        DateTime.UtcNow.AddDays(30), organizationId: null, creatorId: null), token);
                }

                return true;
            },
            new UnitOfWorkOptions { Provider = OrmProvider.PalORM },
            cancellationToken);
    }
}
