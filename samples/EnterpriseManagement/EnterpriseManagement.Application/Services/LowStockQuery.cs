using CrestCreates.Domain.Repositories;
using EnterpriseManagement.Domain.Entities;

namespace EnterpriseManagement.Application.Services;

internal sealed class LowStockQuery(
    ICrestRepositoryBase<StockBalance, Guid> balances,
    ICrestRepositoryBase<Material, Guid> materials)
{
    public IQueryable<Shortage> Deficits(Guid? tenantId = null)
    {
        var stock = balances.GetQueryable();
        if (tenantId is Guid id) stock = stock.Where(balance => balance.TenantId == id);
        var totals = from balance in stock
                     group balance by new { balance.TenantId, balance.MaterialId } into rows
                     select new { rows.Key.TenantId, rows.Key.MaterialId, Quantity = rows.Sum(row => row.Quantity) };
        return from total in totals
               join material in materials.GetQueryable()
                   on new { total.TenantId, Id = total.MaterialId } equals new { material.TenantId, material.Id }
               where material.SafetyStock > 0 && total.Quantity < material.SafetyStock
               select new Shortage
               {
                   TenantId = total.TenantId,
                   MaterialId = total.MaterialId,
                   Quantity = material.SafetyStock - total.Quantity
               };
    }

    internal sealed class Shortage
    {
        public Guid TenantId { get; init; }
        public Guid MaterialId { get; init; }
        public decimal Quantity { get; init; }
    }
}
