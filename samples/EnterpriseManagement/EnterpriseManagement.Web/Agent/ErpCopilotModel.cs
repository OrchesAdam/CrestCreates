using System.Text;
using System.Text.Json;
using CrestCreates.Agent.Orchestration;
using CrestCreates.Platform.Agent.Runtime;
using EnterpriseManagement.Domain.Shared.AgentCopilot;

namespace EnterpriseManagement.Web.Agent;

/// <summary>
/// Deterministic scripted model: it plans from the user text, calls each planned tool once per run,
/// then composes the answer from recorded tool observations. Every step narrates its intent before
/// the tool call (including the concrete draft parameters and the approval consequence), so the
/// conversation reads as reasoning + action + conclusion instead of bare tool invocations.
/// No external model is involved, so the Copilot e2e is reproducible; a real model can replace
/// this registration without runtime changes.
/// </summary>
public sealed class ErpCopilotModel : IAgentChatModel
{
    public ValueTask<AgentChatModelTurn> ExecuteAsync(
        AgentChatModelTurnRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var plan = Plan(request.Context.Task);
        var observed = ObservedTools(request.Messages, request.Context.Execution.RootRunId);
        var next = plan.FirstOrDefault(tool => !observed.Contains(tool.Name));
        if (next is not null)
        {
            var intent = string.Equals(next.Name, ErpCopilotTools.RequisitionDraft, StringComparison.Ordinal)
                ? BuildRequisitionIntent(request)
                : null;
            if (next.Name == ErpCopilotTools.RequisitionDraft && intent is null)
            {
                return ValueTask.FromResult(new AgentChatModelTurn(20,
                    new AgentModelDecision(null, new AgentRunResult(AgentResultKind.Returned, "CopilotAnswer")),
                    ComposeAnswer(request) + " 未确认库存缺口，未发起请购。"));
            }
            var arguments = BuildArguments(next, request, intent);
            var narration = Narrate(next, plan, intent, observed.Count);
            return ValueTask.FromResult(new AgentChatModelTurn(20,
                new AgentModelDecision(new AgentToolSelection(next.Name, arguments), null),
                narration));
        }

        return ValueTask.FromResult(new AgentChatModelTurn(20,
            new AgentModelDecision(null, new AgentRunResult(AgentResultKind.Returned, "CopilotAnswer")),
            ComposeAnswer(request)));
    }

    private static IReadOnlyList<ErpCopilotTool> Plan(string task)
    {
        static ErpCopilotTool Get(string name) => ErpCopilotTools.Find(name)!;

        if (task.StartsWith("起草补货请购 物料=", StringComparison.Ordinal))
        {
            return [Get(ErpCopilotTools.StockBalances), Get(ErpCopilotTools.RequisitionDraft)];
        }

        if (ContainsAny(task, "交付", "风险", "预警"))
        {
            return
            [
                Get(ErpCopilotTools.CrmLeads),
                Get(ErpCopilotTools.ProductionOrders),
                Get(ErpCopilotTools.StockBalances),
                Get(ErpCopilotTools.AnnouncementDraft)
            ];
        }

        if (ContainsAny(task, "请购", "采购", "补货"))
        {
            return [Get(ErpCopilotTools.StockBalances), Get(ErpCopilotTools.RequisitionDraft)];
        }

        if (ContainsAny(task, "库存", "缺料", "低库存"))
        {
            return [Get(ErpCopilotTools.StockBalances)];
        }

        if (ContainsAny(task, "线索", "客户"))
        {
            return [Get(ErpCopilotTools.CrmLeads)];
        }

        if (ContainsAny(task, "生产", "工单", "MES"))
        {
            return [Get(ErpCopilotTools.ProductionOrders)];
        }

        return [Get(ErpCopilotTools.DashboardSummary)];
    }

    private static HashSet<string> ObservedTools(IReadOnlyList<AgentChatMessageRecord> messages, Guid runId)
        => messages
            .Where(message => message.Role == AgentChatMessageRole.Tool && message.RunId == runId && message.ToolName is not null)
            .Select(message => message.ToolName!)
            .ToHashSet(StringComparer.Ordinal);

    private static string Narrate(
        ErpCopilotTool next, IReadOnlyList<ErpCopilotTool> plan,
        RequisitionIntent? intent, int observedCount)
    {
        var overview = observedCount == 0 && plan.Count > 1
            ? plan.Any(tool => string.Equals(tool.Name, ErpCopilotTools.AnnouncementDraft, StringComparison.Ordinal))
                ? "我会依次查看销售线索、生产订单和库存，汇总结论后起草公告。"
                : plan.Any(tool => string.Equals(tool.Name, ErpCopilotTools.RequisitionDraft, StringComparison.Ordinal))
                    ? "我先查一下库存余额，确认低库存物料后再起草补货请购。"
                    : string.Empty
            : string.Empty;

        var step = next.Name switch
        {
            ErpCopilotTools.StockBalances => "正在查询当前库存余额…",
            ErpCopilotTools.RequisitionDraft => intent is null
                ? "正在提交请购草稿…"
                : $"库存核对完成：{intent.Rationale}。准备起草请购单：{intent.MaterialCode} × {intent.Quantity:0.####}，"
                  + $"尚未询价，提交请购前请补录单价并核对在途订单。该操作属高风险写入，会先进入审批中心，批准后才生成草稿。",
            ErpCopilotTools.AnnouncementDraft => "资料已汇总，准备起草交付风险公告。该操作需审批，批准后才创建草稿。",
            ErpCopilotTools.CrmLeads => "正在查询销售线索…",
            ErpCopilotTools.ProductionOrders => "正在查询生产订单…",
            ErpCopilotTools.DashboardSummary => "正在读取经营看板…",
            _ => $"正在调用「{next.Title}」…"
        };

        return string.IsNullOrEmpty(overview) ? step : $"{overview} {step}";
    }

    private static (string Code, decimal Quantity)? RequestedItem(string task)
    {
        const string prefix = "起草补货请购 物料=";
        var separator = task.LastIndexOf(" 数量=", StringComparison.Ordinal);
        if (task.StartsWith(prefix, StringComparison.Ordinal) && separator > prefix.Length &&
            decimal.TryParse(task[(separator + 4)..], System.Globalization.NumberStyles.AllowDecimalPoint,
                System.Globalization.CultureInfo.InvariantCulture, out var quantity) && quantity > 0)
        {
            return (task[prefix.Length..separator], quantity);
        }

        return null;
    }

    private static JsonElement BuildArguments(
        ErpCopilotTool tool, AgentChatModelTurnRequest request, RequisitionIntent? intent)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            switch (tool.Name)
            {
                case ErpCopilotTools.StockBalances:
                    if (RequestedItem(request.Context.Task) is { } item) writer.WriteString("materialCode", item.Code);
                    var plan = Plan(request.Context.Task);
                    if (plan.Any(t => t.Name == ErpCopilotTools.AnnouncementDraft)) writer.WriteBoolean("checkDelivery", true);
                    if (plan.Any(t => t.Name == ErpCopilotTools.RequisitionDraft)) writer.WriteBoolean("checkPurchases", true);
                    break;
                case ErpCopilotTools.RequisitionDraft:
                    var draft = intent ?? throw new InvalidOperationException("缺少补货依据。");
                    writer.WriteString("materialCode", draft.MaterialCode);
                    writer.WriteNumber("quantity", draft.Quantity);
                    writer.WriteNumber("unitPrice", draft.UnitPrice);
                    writer.WriteString("notes", draft.Notes);
                    break;
                case ErpCopilotTools.AnnouncementDraft:
                    writer.WriteString("title", "交付风险提示（Copilot 起草）");
                    writer.WriteString("content", BuildAnnouncementContent(request));
                    break;
            }

            writer.WriteEndObject();
        }

        using var document = JsonDocument.Parse(stream.ToArray());
        return document.RootElement.Clone();
    }

    private static string BuildAnnouncementContent(AgentChatModelTurnRequest request)
    {
        var lines = request.Messages
            .Where(message => message.Role == AgentChatMessageRole.Tool
                              && message.RunId == request.Context.Execution.RootRunId
                              && message.ToolName != ErpCopilotTools.AnnouncementDraft)
            .Select(message => $"- {ErpCopilotTools.Find(message.ToolName!)?.Title ?? message.ToolName}: {Summarize(message.Content)}");
        return $"Copilot 交付风险巡检摘要（{DateTime.UtcNow:yyyy-MM-dd HH:mm} UTC）\n" + string.Join('\n', lines);
    }

    private sealed record RequisitionIntent(
        string MaterialCode, decimal Quantity, decimal UnitPrice, string Notes, string Rationale);

    private static RequisitionIntent? BuildRequisitionIntent(AgentChatModelTurnRequest request)
    {
        var task = Trim(request.Context.Task, 120);
        var stock = request.Messages.LastOrDefault(message =>
            message.Role == AgentChatMessageRole.Tool
            && message.RunId == request.Context.Execution.RootRunId
            && string.Equals(message.ToolName, ErpCopilotTools.StockBalances, StringComparison.Ordinal));

        if (FindLowStockCandidate(stock?.Content) is { } low)
        {
            var quantity = low.Deficit;
            if (request.Context.Task.StartsWith("起草补货请购 物料=", StringComparison.Ordinal))
            {
                var selected = RequestedItem(request.Context.Task);
                if (selected is null || selected.Value.Code != low.Code || selected.Value.Quantity > quantity)
                {
                    return null;
                }

                quantity = selected.Value.Quantity;
            }
            return new RequisitionIntent(
                low.Code, quantity, 0m,
                $"Copilot 补货建议：{low.Code} 当前库存 {low.OnHand:0.####}，安全库存 {low.Safety:0.####}，待收 {low.Incoming:0.####}（{task}）",
                $"「{low.Code}」现有 {low.OnHand:0.####} 低于安全库存 {low.Safety:0.####}，待收 {low.Incoming:0.####}，建议补货 {quantity:0.####}");
        }

        return null;
    }

    private sealed record LowStock(string Code, decimal OnHand, decimal Safety, decimal Incoming)
    {
        public decimal Deficit => Safety - OnHand - Incoming;
    }

    private static LowStock? FindLowStockCandidate(string? stockContent)
    {
        if (string.IsNullOrWhiteSpace(stockContent))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(stockContent);
            if (!document.RootElement.TryGetProperty("output", out var output)
                || !output.TryGetProperty("items", out var items)
                || items.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            LowStock? best = null;
            foreach (var item in items.EnumerateArray())
            {
                if (!item.TryGetProperty("materialCode", out var codeElement)
                    || !item.TryGetProperty("quantity", out var quantityElement)
                    || !item.TryGetProperty("safetyStock", out var safetyElement))
                {
                    continue;
                }

                var code = codeElement.GetString();
                if (string.IsNullOrWhiteSpace(code))
                {
                    continue;
                }

                var onHand = quantityElement.GetDecimal();
                var safety = safetyElement.GetDecimal();
                if (safety <= 0 || onHand >= safety)
                {
                    continue;
                }

                var incoming = item.TryGetProperty("incoming", out var pending) ? pending.GetDecimal() : 0m;
                var candidate = new LowStock(code, onHand, safety, incoming);
                if (candidate.Deficit <= 0) continue;
                if (best is null || candidate.Deficit > best.Deficit)
                {
                    best = candidate;
                }
            }

            return best;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string ComposeAnswer(AgentChatModelTurnRequest request)
    {
        var runId = request.Context.Execution.RootRunId;
        var toolMessages = request.Messages
            .Where(message => message.Role == AgentChatMessageRole.Tool
                              && message.RunId == runId && message.ToolName is not null)
            .ToList();
        AgentChatMessageRecord? Last(string name) => toolMessages.LastOrDefault(
            message => string.Equals(message.ToolName, name, StringComparison.Ordinal));

        var rejected = toolMessages.LastOrDefault(message =>
            message.Content.Contains("ApprovalRejected", StringComparison.Ordinal));
        if (rejected is not null)
        {
            return $"审批未通过：{Summarize(rejected.Content)}。本次没有生成业务草稿。";
        }

        var lines = new List<string>();
        if (Last(ErpCopilotTools.StockBalances) is { } stock)
        {
            lines.Add(DescribeStock(stock.Content));
        }

        if (Last(ErpCopilotTools.RequisitionDraft) is { } requisition)
        {
            lines.Add(DescribeRequisition(requisition.Content));
        }

        if (Last(ErpCopilotTools.AnnouncementDraft) is { } announcement)
        {
            lines.Add(DescribeAnnouncement(announcement.Content));
        }

        if (Last(ErpCopilotTools.CrmLeads) is { } leads)
        {
            lines.Add($"销售线索：{ReadCount(leads.Content)} 条（详见 CRM 销售漏斗）。");
        }

        if (Last(ErpCopilotTools.ProductionOrders) is { } production)
        {
            lines.Add($"生产订单：{ReadCount(production.Content)} 条（详见 MES 生产订单页）。");
        }

        if (Last(ErpCopilotTools.DashboardSummary) is { } dashboard)
        {
            lines.Add(DescribeDashboard(dashboard.Content));
        }

        return lines.Count == 0
            ? "已完成本次请求，但没有可汇总的工具结果。"
            : string.Join("\n", lines);
    }

    private static string DescribeStock(string content)
    {
        try
        {
            using var document = JsonDocument.Parse(content);
            if (!document.RootElement.TryGetProperty("output", out var output))
            {
                return "库存扫描：输出不可解析。";
            }

            if (output.TryGetProperty("delivery", out var delivery)) return delivery.GetString() ?? "无法核对发货库存";
            var count = output.TryGetProperty("count", out var countElement) ? countElement.GetInt32() : 0;
            if (count == 0)
            {
                return "库存扫描：当前没有库存余额记录（尚未发生过账），无法判断低库存。";
            }

            var lowStock = new List<string>();
            if (output.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in items.EnumerateArray())
                {
                    if (item.TryGetProperty("materialCode", out var code)
                        && item.TryGetProperty("quantity", out var quantity)
                        && item.TryGetProperty("safetyStock", out var safety)
                        && safety.GetDecimal() > 0 && quantity.GetDecimal() < safety.GetDecimal())
                    {
                        lowStock.Add($"{code.GetString()} {quantity.GetDecimal():0.####}/{safety.GetDecimal():0.####}");
                    }
                }
            }

            var lowCount = output.TryGetProperty("lowCount", out var total) ? total.GetInt32() : lowStock.Count;
            return lowStock.Count == 0
                ? $"库存扫描：共 {count} 条余额记录，暂无低于安全库存的物料。"
                : $"库存扫描：共 {count} 条余额记录，低库存 {lowCount} 项（{string.Join("、", lowStock.Take(3))}）。";
        }
        catch (JsonException)
        {
            return "库存扫描：输出不可解析。";
        }
    }

    private static string DescribeRequisition(string content)
    {
        try
        {
            using var document = JsonDocument.Parse(content);
            var output = document.RootElement.GetProperty("output");
            var number = output.GetProperty("requisitionNumber").GetString();
            var materialCode = output.GetProperty("materialCode").GetString();
            var quantity = output.GetProperty("quantity").GetDecimal();
            var total = output.GetProperty("totalAmount").GetDecimal();
            return $"已生成请购草稿 {number}：{materialCode} × {quantity:0.####}（金额 ¥{total:0.##}）。"
                   + "草稿仍需你在「采购与库存 → 请购单」页面确认并提交审批。";
        }
        catch (JsonException)
        {
            return "请购草稿结果不可解析，请到请购单页确认。";
        }
    }

    private static string DescribeAnnouncement(string content)
    {
        try
        {
            using var document = JsonDocument.Parse(content);
            var output = document.RootElement.GetProperty("output");
            var title = output.TryGetProperty("title", out var titleElement) ? titleElement.GetString() : null;
            var id = output.GetProperty("announcementId").GetString();
            return $"公告草稿已创建：{title}（ID {id}），可在「协同办公 → 公告」查看并发布。";
        }
        catch (JsonException)
        {
            return "公告草稿结果不可解析，请到公告页确认。";
        }
    }

    private static string DescribeDashboard(string content)
    {
        try
        {
            using var document = JsonDocument.Parse(content);
            var output = document.RootElement.GetProperty("output");
            decimal Read(string name) => output.TryGetProperty(name, out var element) ? element.GetDecimal() : 0m;
            return $"经营看板：待审批请购 {Read("pendingRequisitions"):0} 单，低库存物料 {Read("lowStockMaterials"):0} 项，"
                   + $"本月采购 ¥{Read("monthlyPurchaseAmount"):0.##}，销售 ¥{Read("monthlySalesAmount"):0.##}。";
        }
        catch (JsonException)
        {
            return "经营看板：输出不可解析。";
        }
    }

    private static int ReadCount(string content)
    {
        try
        {
            using var document = JsonDocument.Parse(content);
            return document.RootElement.TryGetProperty("output", out var output)
                   && output.TryGetProperty("count", out var count) ? count.GetInt32() : 0;
        }
        catch (JsonException)
        {
            return 0;
        }
    }

    private static string Summarize(string content)
    {
        try
        {
            using var document = JsonDocument.Parse(content);
            var root = document.RootElement;
            var code = root.TryGetProperty("code", out var codeElement) ? codeElement.GetString() : null;
            if (string.Equals(code, "ApprovalRejected", StringComparison.Ordinal))
            {
                var comment = root.TryGetProperty("output", out var rejectedOutput)
                              && rejectedOutput.TryGetProperty("comment", out var commentElement)
                    ? commentElement.GetString()
                    : null;
                return string.IsNullOrWhiteSpace(comment) ? "审批被驳回" : $"审批被驳回：{comment}";
            }

            if (root.TryGetProperty("output", out var output))
            {
                if (output.TryGetProperty("delivery", out var delivery))
                {
                    return delivery.GetString() ?? "无法核对发货库存";
                }

                if (output.TryGetProperty("count", out var count))
                {
                    return $"返回 {count.GetInt32()} 条记录";
                }

                if (output.TryGetProperty("requisitionNumber", out var requisitionNumber))
                {
                    return $"草稿已创建 {requisitionNumber.GetString()}";
                }

                if (output.TryGetProperty("announcementId", out var announcementId))
                {
                    return $"公告草稿 {announcementId.GetString()} 已创建";
                }
            }

            return code ?? "已完成";
        }
        catch (JsonException)
        {
            return "输出不可解析";
        }
    }

    private static bool ContainsAny(string text, params string[] keywords)
        => keywords.Any(keyword => text.Contains(keyword, StringComparison.OrdinalIgnoreCase));

    private static string Trim(string value, int maxLength)
        => value.Length <= maxLength ? value : value[..maxLength];
}
