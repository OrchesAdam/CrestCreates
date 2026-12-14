using CrestCreates.Data.Abstractions;
using CrestCreates.Domain.Repositories;
using CrestCreates.Domain.Repositories.Permission;
using CrestCreates.MultiTenancy.Abstract;
using CrestCreates.Scheduling.Jobs;
using EnterpriseManagement.Application.Services;
using EnterpriseManagement.Domain.Entities;
using EnterpriseManagement.Domain.Shared.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace EnterpriseManagement.Application.Jobs;

/// <summary>
/// P3.3 proactive collaboration: the scan drafts one replenishment requisition per low-stock
/// material and tenant; a human still reviews and submits it through the normal requisition
/// approval chain. Drafts are deduplicated by a stable marker note, and the requester is the
/// tenant admin resolved from configuration (the Agent never signs business documents itself).
/// </summary>
public sealed class LowStockScanJob(
    ICurrentTenant tenant,
    ICrestRepositoryBase<StockBalance, Guid> balances,
    ICrestRepositoryBase<Material, Guid> materials,
    ICrestRepositoryBase<PurchaseRequisition, Guid> requisitions,
    IUserRepository users,
    IUnitOfWorkManager unitOfWorkManager,
    IConfiguration configuration,
    ILogger<LowStockScanJob> logger) : IJob
{
    private const string NotesPrefix = "Copilot 低库存补货建议";

    public async Task ExecuteAsync(JobExecutionContext<NoArgs> context, CancellationToken ct = default)
    {
        List<Guid> tenantIds;
        using (tenant.Change((ITenantInfo?)null))
        {
            var stock = balances.GetQueryable();
            var materialRows = materials.GetQueryable();
            tenantIds = await (from balance in stock
                               join material in materialRows
                                   on new { balance.TenantId, Id = balance.MaterialId }
                                   equals new { material.TenantId, material.Id }
                               where balance.Quantity < material.SafetyStock
                               select balance.TenantId)
                .Distinct()
                .ToListAsync(ct);
        }

        logger.LogInformation("ERP low-stock scan found {TenantCount} tenants with low stock.", tenantIds.Count);
        var adminUserName = configuration["SeedIdentity:AdminUserName"] ?? "admin";
        var drafted = 0;
        foreach (var tenantId in tenantIds)
        {
            var tenantKey = tenantId.ToString();
            using var tenantScope = await tenant.ChangeAsync(tenantKey);
            var requester = await users.FindByUserNameAsync(adminUserName, tenantKey, ct);
            if (requester is null)
            {
                logger.LogWarning(
                    "ERP low-stock scan skipped tenant {TenantId}: requester '{UserName}' is missing.",
                    tenantKey, adminUserName);
                continue;
            }

            var lowStock = await new LowStockQuery(balances, materials).MaterialIds(tenantId).ToListAsync(ct);
            drafted += await unitOfWorkManager.ExecuteAsync(
                token => DraftAsync(tenantId, requester.Id.ToString(), lowStock, token),
                new UnitOfWorkOptions { Provider = OrmProvider.EfCore },
                ct);
        }

        logger.LogInformation("ERP low-stock scan drafted {DraftCount} requisitions.", drafted);
    }

    private async Task<int> DraftAsync(
        Guid tenantId, string requesterId, List<Guid> materialIds, CancellationToken cancellationToken)
    {
        if (materialIds.Count == 0)
        {
            return 0;
        }

        var rows = await materials.GetQueryable()
            .Where(material => material.TenantId == tenantId && materialIds.Contains(material.Id))
            .ToListAsync(cancellationToken);
        var drafted = 0;
        foreach (var material in rows)
        {
            var marker = $"{NotesPrefix}：{material.Code}（低库存扫描自动生成，待人工提交）";
            if (await requisitions.AnyAsync(
                    entry => entry.TenantId == tenantId
                             && entry.Status == RequisitionStatus.Draft
                             && entry.Notes == marker,
                    cancellationToken))
            {
                continue;
            }

            var number = await GenerateNumberAsync(cancellationToken);
            var requisition = new PurchaseRequisition(Guid.NewGuid(), number, requesterId, tenantId);
            requisition.SetNotes(marker);
            requisition.ReplaceLines(
            [
                new PurchaseRequisitionLine(
                    Guid.NewGuid(), requisition.Id, material.Id,
                    material.SafetyStock > 0 ? material.SafetyStock : 1m, 0, 0, tenantId)
            ]);
            requisition.CreationTime = DateTime.UtcNow;
            await requisitions.InsertAsync(requisition, cancellationToken);
            drafted++;
        }

        return drafted;
    }

    private async Task<string> GenerateNumberAsync(CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var candidate = $"PR-SCAN-{DateTime.UtcNow:yyyyMMdd}-{Random.Shared.Next(0x100000, 0x1000000):X6}";
            if (!await requisitions.AnyAsync(entry => entry.Number == candidate, cancellationToken))
            {
                return candidate;
            }
        }

        throw new InvalidOperationException("无法为低库存补货草稿生成唯一编号（重试已用尽）。");
    }
}
