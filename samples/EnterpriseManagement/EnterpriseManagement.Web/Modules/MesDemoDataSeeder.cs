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
/// P1.6：MES 模块种子——为宿主主租户幂等写入两条演示生产订单。
/// 租户身份经 EF 宿主目录解析（身份真相不路由到 PalORM 业务库），
/// 业务写入运行在显式 <see cref="OrmProvider.PalORM"/> 帧内。
/// </summary>
public sealed class MesDemoDataSeeder
{
    private static readonly (string OrderNumber, string MaterialCode, int Quantity, int PlannedInDays)[] DemoOrders =
    [
        ("MES-PO-0001", "MAT-001", 100, 2),
        ("MES-PO-0002", "MAT-002", 50, 4)
    ];

    private readonly EnterpriseManagementDbContext _dbContext;
    private readonly IConfiguration _configuration;
    private readonly ICurrentTenant _currentTenant;
    private readonly IMesProductionOrderRepository _repository;
    private readonly IUnitOfWorkManager _unitOfWorkManager;
    private readonly ILogger<MesDemoDataSeeder> _logger;

    public MesDemoDataSeeder(
        EnterpriseManagementDbContext dbContext,
        IConfiguration configuration,
        ICurrentTenant currentTenant,
        IMesProductionOrderRepository repository,
        IUnitOfWorkManager unitOfWorkManager,
        ILogger<MesDemoDataSeeder> logger)
    {
        _dbContext = dbContext;
        _configuration = configuration;
        _currentTenant = currentTenant;
        _repository = repository;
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
            _logger.LogWarning("MES demo seed skipped: primary tenant '{TenantName}' is not available.", tenantName);
            return;
        }

        _currentTenant.SetTenantId(tenant.Id.ToString());
        var tenantId = tenant.Id.ToString();
        var now = DateTime.UtcNow;

        await _unitOfWorkManager.ExecuteAsync(
            async token =>
            {
                var existing = await _repository.GetListAsync(token);
                var existingNumbers = existing
                    .Select(order => order.OrderNumber)
                    .ToHashSet(StringComparer.Ordinal);
                foreach (var (orderNumber, materialCode, quantity, plannedInDays) in DemoOrders)
                {
                    if (existingNumbers.Contains(orderNumber))
                        continue;
                    var order = new MesProductionOrder(
                        Guid.NewGuid(),
                        tenantId,
                        orderNumber,
                        materialCode,
                        quantity,
                        now.AddDays(plannedInDays),
                        organizationId: null,
                        creatorId: null);
                    await _repository.InsertAsync(order, token);
                }

                return true;
            },
            new UnitOfWorkOptions { Provider = OrmProvider.PalORM },
            cancellationToken);
    }
}
