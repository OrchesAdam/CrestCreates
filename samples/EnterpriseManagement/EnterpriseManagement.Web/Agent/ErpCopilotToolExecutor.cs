using System.Text.Json;
using CrestCreates.Agent.Orchestration;
using CrestCreates.Data.Abstractions;
using CrestCreates.Domain.Repositories;
using CrestCreates.Platform.Agent.Runtime;
using EnterpriseManagement.Application.Contracts.Interfaces;
using EnterpriseManagement.Domain.Entities;
using EnterpriseManagement.Domain.Shared.AgentCopilot;
using EnterpriseManagement.Domain.Shared.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace EnterpriseManagement.Web.Agent;

/// <summary>
/// Business tool catalog executor (the catalog stays in the sample). Every invocation passes the
/// tool governor (actor identity, effective permissions, input schema) before touching business
/// services; reads and approved drafts run with the trusted run actor context.
/// </summary>
public sealed class ErpCopilotToolExecutor(
    IDashboardAppService dashboard,
    IStockBalanceAppService stockBalances,
    IMesProductionOrderAppService productionOrders,
    ICrmPipelineAppService crmPipeline,
    IPurchaseRequisitionRepository requisitions,
    ICrestRepositoryBase<Material, Guid> materials,
    IOaRepository oa,
    IUnitOfWorkManager unitOfWorkManager,
    ISalesOrderAppService salesOrders,
    IPurchaseOrderAppService purchaseOrders,
    ErpCopilotToolGovernor governor,
    ILogger<ErpCopilotToolExecutor> logger) : IAgentRunToolExecutor
{
    public async ValueTask<AgentToolObservation> InvokeAsync(
        AgentRunContext context, Guid operationId, AgentToolSelection selection, CancellationToken cancellationToken)
    {
        try
        {
            var decision = await governor.EvaluateAsync(context, selection, cancellationToken);
            if (decision.Rejection is { } rejection)
            {
                return rejection;
            }

            return await DispatchAsync(context, selection.Name, decision.Arguments, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogError(
                exception,
                "ERP Copilot tool {Tool} failed for run {RunId}.",
                selection.Name,
                context.Owner.RunId);
            return Json("TOOL_FAILED", false, writer => writer.WriteString("error", "工具执行失败，请稍后重试。"));
        }
    }

    private Task<AgentToolObservation> DispatchAsync(
        AgentRunContext context,
        string toolName,
        JsonElement arguments,
        CancellationToken cancellationToken) => toolName switch
    {
        ErpCopilotTools.DashboardSummary => DashboardAsync(cancellationToken),
        ErpCopilotTools.StockBalances => StockBalancesAsync(arguments, cancellationToken),
        ErpCopilotTools.ProductionOrders => ProductionOrdersAsync(cancellationToken),
        ErpCopilotTools.CrmLeads => CrmLeadsAsync(cancellationToken),
        ErpCopilotTools.RequisitionDraft => DraftRequisitionAsync(context, arguments, cancellationToken),
        ErpCopilotTools.AnnouncementDraft => DraftAnnouncementAsync(context, arguments, cancellationToken),
        _ => Task.FromResult(new AgentToolObservation("UNKNOWN_TOOL", false, null))
    };

    private async Task<AgentToolObservation> DashboardAsync(CancellationToken cancellationToken)
    {
        var summary = await dashboard.GetSummaryAsync(cancellationToken);
        return Json("OK", true, writer =>
        {
            writer.WriteNumber("pendingRequisitions", summary.PendingRequisitionCount);
            writer.WriteNumber("lowStockMaterials", summary.LowStockMaterialCount);
            writer.WriteNumber("monthlyPurchaseAmount", summary.MonthlyPurchaseAmount);
            writer.WriteNumber("monthlySalesAmount", summary.MonthlySalesAmount);
            writer.WriteNumber("outstandingReceivable", summary.OutstandingReceivableAmount);
            writer.WriteNumber("outstandingPayable", summary.OutstandingPayableAmount);
        });
    }

    private async Task<AgentToolObservation> StockBalancesAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        var items = await stockBalances.GetAllAsync(cancellationToken);
        var materialsById = (await materials.GetListAsync(cancellationToken))
            .ToDictionary(material => material.Id);
        var code = ReadString(arguments, "materialCode");
        string? delivery = null;
        if (ReadBoolean(arguments, "checkDelivery"))
        {
            var orders = await salesOrders.GetAllAsync(cancellationToken);
            var stock = items.GroupBy(b => (b.MaterialId, b.WarehouseId, b.StorageLocationId))
                .ToDictionary(g => g.Key, g => g.Sum(b => b.Quantity));
            var risks = new List<string>();
            foreach (var order in orders.Where(o => o.Status is SalesOrderStatus.Approved or SalesOrderStatus.PartiallyShipped))
            {
                foreach (var group in order.Lines.GroupBy(l => (l.MaterialId, l.WarehouseId, l.StorageLocationId)))
                {
                    var need = group.Sum(l => l.Quantity - l.ShippedQuantity);
                    var available = Math.Max(0, stock.GetValueOrDefault(group.Key));
                    if (need <= available) continue;
                    var material = materialsById.GetValueOrDefault(group.Key.MaterialId);
                    risks.Add($"{order.Number} · {material?.Name} 待发 {need:0.####}，指定库位现有 {available:0.####}，缺 {need - available:0.####}");
                }
            }

            delivery = risks.Count == 0 ? "逐单核对后，未发现指定库位缺货。" :
                $"逐单核对发现 {risks.Count} 处缺口，未做跨单预留。请核对调拨和生产进度。" + string.Join("；", risks.Take(5));
        }

        var inbound = new Dictionary<Guid, decimal>();
        if (ReadBoolean(arguments, "checkPurchases"))
        {
            var orders = await purchaseOrders.GetAllAsync(cancellationToken);
            inbound = orders.Where(o => o.Status is PurchaseOrderStatus.Confirmed or PurchaseOrderStatus.PartiallyReceived)
                .SelectMany(o => o.Lines).GroupBy(l => l.MaterialId)
                .ToDictionary(g => g.Key, g => g.Sum(l => Math.Max(0, l.Quantity - l.ReceivedQuantity)));
        }

        // Rank after aggregation, before limiting the model context.
        var totals = items.GroupBy(row => new { row.TenantId, row.MaterialId })
            .Select(group => new
            {
                Material = materialsById.GetValueOrDefault(group.Key.MaterialId),
                Quantity = group.Sum(row => row.Quantity)
            })
            .Where(row => row.Material is not null && (code is null || row.Material.Code == code))
            .OrderByDescending(row => row.Material!.SafetyStock > 0 ? row.Material.SafetyStock - row.Quantity - inbound.GetValueOrDefault(row.Material.Id) : decimal.MinValue)
            .ThenBy(row => row.Material!.Code, StringComparer.Ordinal)
            .ToList();
        return Json("OK", true, writer =>
        {
            if (delivery is not null) writer.WriteString("delivery", delivery);
            writer.WriteNumber("count", items.Count);
            writer.WriteNumber("lowCount", totals.Count(row => row.Material!.SafetyStock > 0 && row.Quantity < row.Material.SafetyStock));
            writer.WriteStartArray("items");
            foreach (var row in totals.Take(20))
            {
                var material = row.Material!;
                writer.WriteStartObject();
                writer.WriteString("materialId", material.Id);
                writer.WriteString("materialCode", material.Code);
                writer.WriteString("materialName", material.Name);
                writer.WriteNumber("safetyStock", material.SafetyStock);
                writer.WriteNumber("quantity", row.Quantity);
                writer.WriteNumber("incoming", inbound.GetValueOrDefault(material.Id));
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        });
    }

    private async Task<AgentToolObservation> ProductionOrdersAsync(CancellationToken cancellationToken)
    {
        var orders = await productionOrders.GetAllAsync(cancellationToken);
        return Json("OK", true, writer =>
        {
            writer.WriteNumber("count", orders.Count);
            writer.WriteStartArray("items");
            foreach (var order in orders.Take(20))
            {
                writer.WriteStartObject();
                writer.WriteString("orderNumber", order.OrderNumber);
                writer.WriteString("materialCode", order.MaterialCode);
                writer.WriteString("status", order.Status.ToString());
                writer.WriteNumber("quantity", order.Quantity);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        });
    }

    private async Task<AgentToolObservation> CrmLeadsAsync(CancellationToken cancellationToken)
    {
        var leads = await crmPipeline.GetLeadsAsync(cancellationToken);
        return Json("OK", true, writer =>
        {
            writer.WriteNumber("count", leads.Count);
            writer.WriteStartArray("items");
            foreach (var lead in leads.Take(20))
            {
                writer.WriteStartObject();
                writer.WriteString("code", lead.Code);
                writer.WriteString("name", lead.Name);
                writer.WriteString("status", lead.Status.ToString());
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        });
    }

    private Task<AgentToolObservation> DraftRequisitionAsync(
        AgentRunContext context, JsonElement arguments, CancellationToken cancellationToken)
    {
        var materialCode = ReadString(arguments, "materialCode") ?? "MAT-001";
        var quantity = ReadDecimal(arguments, "quantity") ?? 5m;
        var unitPrice = ReadDecimal(arguments, "unitPrice") ?? 100m;
        var notes = ReadString(arguments, "notes");
        if (!Guid.TryParse(context.Execution.TenantId, out var tenantId) || tenantId == Guid.Empty)
        {
            return Task.FromResult(
                Json("TENANT_REQUIRED", false, writer => writer.WriteString("error", "运行缺少租户上下文。")));
        }

        return unitOfWorkManager.ExecuteAsync(async token =>
        {
            var material = await materials.GetQueryable().FirstOrDefaultAsync(
                entry => entry.Code == materialCode && entry.TenantId == tenantId, token);
            if (material is null)
            {
                return Json("MATERIAL_NOT_FOUND", false, writer => writer.WriteString("error", "指定物料不存在。"));
            }

            var number = await GenerateRequisitionNumberAsync(token);
            var requisition = new PurchaseRequisition(Guid.NewGuid(), number, context.ActorId, tenantId);
            requisition.SetNotes(notes);
            requisition.ReplaceLines(
            [
                new PurchaseRequisitionLine(
                    Guid.NewGuid(), requisition.Id, material.Id, quantity, unitPrice, 0, tenantId)
            ]);
            requisition.CreationTime = DateTime.UtcNow;
            if (Guid.TryParse(context.ActorId, out var creator))
            {
                requisition.CreatorId = creator;
            }

            await requisitions.InsertAsync(requisition, token);
            return Json("REQUISITION_DRAFTED", true, writer =>
            {
                writer.WriteString("requisitionId", requisition.Id);
                writer.WriteString("requisitionNumber", number);
                writer.WriteString("status", "Draft");
                writer.WriteString("materialCode", materialCode);
                writer.WriteNumber("quantity", quantity);
                writer.WriteNumber("totalAmount", quantity * unitPrice);
            });
        }, new UnitOfWorkOptions { Provider = OrmProvider.EfCore }, cancellationToken);
    }

    private Task<AgentToolObservation> DraftAnnouncementAsync(
        AgentRunContext context, JsonElement arguments, CancellationToken cancellationToken)
    {
        var title = ReadString(arguments, "title") ?? "Copilot 公告草稿";
        var content = ReadString(arguments, "content") ?? $"Copilot 巡检草稿（{DateTime.UtcNow:O}）";
        var tenantId = context.Execution.TenantId;
        if (string.IsNullOrWhiteSpace(tenantId))
        {
            return Task.FromResult(
                Json("TENANT_REQUIRED", false, writer => writer.WriteString("error", "运行缺少租户上下文。")));
        }

        return unitOfWorkManager.ExecuteAsync(async token =>
        {
            var announcement = new OaAnnouncement(
                Guid.NewGuid(), tenantId, Trim(title, 200), Trim(content, 4000), null, context.ActorId);
            await oa.InsertAnnouncementAsync(announcement, token);
            return Json("ANNOUNCEMENT_DRAFTED", true, writer =>
            {
                writer.WriteString("announcementId", announcement.Id);
                writer.WriteString("title", announcement.Title);
                writer.WriteString("status", announcement.Status.ToString());
            });
        }, new UnitOfWorkOptions { Provider = OrmProvider.PalORM }, cancellationToken);
    }

    private async Task<string> GenerateRequisitionNumberAsync(CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var candidate = $"PR-AI-{DateTime.UtcNow:yyyyMMdd}-{Random.Shared.Next(0x100000, 0x1000000):X6}";
            if (!await requisitions.AnyAsync(entry => entry.Number == candidate, cancellationToken))
            {
                return candidate;
            }
        }

        throw new InvalidOperationException("无法为 Copilot 请购草稿生成唯一编号（重试已用尽）。");
    }

    private static AgentToolObservation Json(
        string code, bool succeeded, Action<Utf8JsonWriter> write)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            write(writer);
            writer.WriteEndObject();
        }

        using var document = JsonDocument.Parse(stream.ToArray());
        return new AgentToolObservation(code, succeeded, document.RootElement.Clone());
    }

    private static string? ReadString(JsonElement arguments, string name)
        => arguments.ValueKind == JsonValueKind.Object
           && arguments.TryGetProperty(name, out var value)
           && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static bool ReadBoolean(JsonElement arguments, string name)
        => arguments.ValueKind == JsonValueKind.Object
           && arguments.TryGetProperty(name, out var value)
           && value.ValueKind == JsonValueKind.True;

    private static decimal? ReadDecimal(JsonElement arguments, string name)
        => arguments.ValueKind == JsonValueKind.Object
           && arguments.TryGetProperty(name, out var value)
           && value.ValueKind == JsonValueKind.Number
           && value.TryGetDecimal(out var number)
            ? number
            : null;

    private static string Trim(string value, int maxLength)
        => value.Length <= maxLength ? value : value[..maxLength];
}
