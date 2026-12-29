using CrestCreates.Authorization.Abstractions;
using CrestCreates.Core.Abstractions.Identity;
using CrestCreates.Data.Abstractions;
using CrestCreates.Domain.Repositories;
using CrestCreates.Domain.Repositories.Permission;
using CrestCreates.MultiTenancy.Abstract;
using CrestCreates.Scheduling.Jobs;
using EnterpriseManagement.Application.Services;
using EnterpriseManagement.Application.Contracts.Interfaces;
using EnterpriseManagement.Domain.Entities;
using EnterpriseManagement.Domain.Shared.Enums;
using EnterpriseManagement.Domain.Shared.Permissions;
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
    ILogger<LowStockScanJob> logger,
    ISystemSubjectExecutionScope systemScopes,
    IPermissionChecker permissionChecker,
    IPurchaseOrderRepository? orders = null) : IJob
{
    private const string NotesPrefix = "Copilot 低库存补货建议";
    private static readonly PermissionName[] RequiredPermissions =
    [
        new(ErpPermissions.StockBalances.Search),
        new(ErpPermissions.Materials.Search),
        new(ErpPermissions.PurchaseRequisitions.Create)
    ];
    private static readonly SystemSubject SystemActor = new("erp.job.low-stock-scan", RequiredPermissions);

    public async Task ExecuteAsync(JobExecutionContext<NoArgs> context, CancellationToken ct = default)
    {
        using var systemFrame = systemScopes.Begin(SystemActor);
        foreach (var permission in RequiredPermissions)
        {
            await permissionChecker.CheckAsync(permission);
        }

        List<Guid> tenantIds;
        using (tenant.Change((ITenantInfo?)null))
        {
            tenantIds = await new LowStockQuery(balances, materials).Deficits()
                .Select(row => row.TenantId)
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
            using var tenantFrame = systemScopes.Begin(SystemActor, tenantKey);
            var requester = await users.FindByUserNameAsync(adminUserName, tenantKey, ct);
            if (requester is null)
            {
                logger.LogWarning(
                    "ERP low-stock scan skipped tenant {TenantId}: requester '{UserName}' is missing.",
                    tenantKey, adminUserName);
                continue;
            }

            var lowStock = await new LowStockQuery(balances, materials).Deficits(tenantId)
                .ToDictionaryAsync(row => row.MaterialId, row => row.Quantity, ct);
            drafted += await unitOfWorkManager.ExecuteAsync(
                token => DraftAsync(tenantId, requester.Id.ToString(), lowStock, token),
                new UnitOfWorkOptions { Provider = OrmProvider.EfCore },
                ct);
        }

        logger.LogInformation("ERP low-stock scan drafted {DraftCount} requisitions.", drafted);
    }

    private async Task<int> DraftAsync(
        Guid tenantId, string requesterId, Dictionary<Guid, decimal> deficits, CancellationToken cancellationToken)
    {
        var materialIds = deficits.Keys.ToArray();
        if (materialIds.Length == 0)
        {
            return 0;
        }

        if (orders is not null)
        {
            var purchases = await orders.GetQueryable()
                .Where(o => o.TenantId == tenantId && (o.Status == PurchaseOrderStatus.Draft ||
                    o.Status == PurchaseOrderStatus.Confirmed || o.Status == PurchaseOrderStatus.PartiallyReceived))
                .SelectMany(o => o.Lines.Select(l => new { o.Status, l.MaterialId, l.Quantity, l.ReceivedQuantity }))
                .Where(l => materialIds.Contains(l.MaterialId))
                .ToListAsync(cancellationToken);
            foreach (var line in purchases)
            {
                deficits[line.MaterialId] -= line.Status == PurchaseOrderStatus.Draft
                    ? deficits[line.MaterialId] : Math.Max(0, line.Quantity - line.ReceivedQuantity);
            }
        }

        var pending = await requisitions.GetQueryable()
            .Where(r => r.TenantId == tenantId && (r.Status == RequisitionStatus.Draft ||
                r.Status == RequisitionStatus.PendingApproval || r.Status == RequisitionStatus.Approved))
            .SelectMany(r => r.Lines.Select(l => l.MaterialId))
            .Where(id => materialIds.Contains(id)).Distinct().ToListAsync(cancellationToken);
        materialIds = materialIds.Where(id => deficits[id] > 0 && !pending.Contains(id)).ToArray();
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
                    deficits[material.Id], 0, 0, tenantId)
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
