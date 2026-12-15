using System.Text.Json;
using CrestCreates.Agent.Orchestration;
using CrestCreates.Data.Abstractions;
using CrestCreates.Domain.Repositories;
using CrestCreates.Platform.Agent.Runtime;
using EnterpriseManagement.Application.Contracts.Interfaces;
using EnterpriseManagement.Domain.Entities;
using EnterpriseManagement.Domain.Shared.AgentCopilot;
using Microsoft.EntityFrameworkCore;

namespace EnterpriseManagement.Web.Agent;

/// <summary>
/// Business tool catalog executor (the catalog stays in the sample). Reads call the ERP query
/// services under the current frame; high-risk drafts write with the run actor as creator and are
/// admitted only after the framework approval gate resumed the run.
/// </summary>
public sealed class ErpCopilotToolExecutor(
    IDashboardAppService dashboard,
    IStockBalanceAppService stockBalances,
    IMesProductionOrderAppService productionOrders,
    ICrmPipelineAppService crmPipeline,
    IPurchaseRequisitionRepository requisitions,
    ICrestRepositoryBase<Material, Guid> materials,
    IOaRepository oa,
    IUnitOfWorkManager unitOfWorkManager) : IAgentRunToolExecutor
{
    public async ValueTask<AgentToolObservation> InvokeAsync(
        AgentRunContext context, Guid operationId, AgentToolSelection selection, CancellationToken cancellationToken)
    {
        try
        {
            return selection.Name switch
            {
                ErpCopilotTools.DashboardSummary => await DashboardAsync(cancellationToken),
                ErpCopilotTools.StockBalances => await StockBalancesAsync(cancellationToken),
                ErpCopilotTools.ProductionOrders => await ProductionOrdersAsync(cancellationToken),
                ErpCopilotTools.CrmLeads => await CrmLeadsAsync(cancellationToken),
                ErpCopilotTools.RequisitionDraft => await DraftRequisitionAsync(
                    context, selection, cancellationToken),
                ErpCopilotTools.AnnouncementDraft => await DraftAnnouncementAsync(
                    context, selection, cancellationToken),
                _ => new AgentToolObservation("UNKNOWN_TOOL", false, null)
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            return Json("TOOL_FAILED", false, writer => writer.WriteString("error", exception.Message));
        }
    }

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

    private async Task<AgentToolObservation> StockBalancesAsync(CancellationToken cancellationToken)
    {
        var items = await stockBalances.GetAllAsync(cancellationToken);
        var materialsById = (await materials.GetListAsync(cancellationToken))
            .ToDictionary(material => material.Id);
        return Json("OK", true, writer =>
        {
            writer.WriteNumber("count", items.Count);
            writer.WriteStartArray("items");
            foreach (var item in items.Take(20))
            {
                var material = materialsById.GetValueOrDefault(item.MaterialId);
                writer.WriteStartObject();
                writer.WriteString("materialId", item.MaterialId);
                if (material is not null)
                {
                    writer.WriteString("materialCode", material.Code);
                    writer.WriteString("materialName", material.Name);
                    writer.WriteNumber("safetyStock", material.SafetyStock);
                }
                writer.WriteString("warehouseId", item.WarehouseId);
                writer.WriteNumber("quantity", item.Quantity);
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
        AgentRunContext context, AgentToolSelection selection, CancellationToken cancellationToken)
    {
        var arguments = selection.Arguments ?? EmptyObject();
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
                              entry => entry.Code == materialCode && entry.TenantId == tenantId, token)
                          ?? throw new InvalidOperationException($"物料 {materialCode} 不存在。");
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
        AgentRunContext context, AgentToolSelection selection, CancellationToken cancellationToken)
    {
        var arguments = selection.Arguments ?? EmptyObject();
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

    private static JsonElement EmptyObject()
    {
        using var document = JsonDocument.Parse("{}");
        return document.RootElement.Clone();
    }

    private static string? ReadString(JsonElement arguments, string name)
        => arguments.ValueKind == JsonValueKind.Object
           && arguments.TryGetProperty(name, out var value)
           && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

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
