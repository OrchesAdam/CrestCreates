using System.Text;
using System.Text.Json;
using CrestCreates.Agent.Orchestration;
using CrestCreates.Platform.Agent.Runtime;
using EnterpriseManagement.Domain.Shared.AgentCopilot;

namespace EnterpriseManagement.Web.Agent;

/// <summary>
/// Deterministic scripted model: it plans from the user text, calls each planned tool once per run,
/// then composes the answer from recorded tool observations. No external model is involved, so the
/// Copilot e2e is reproducible; a real model can replace this registration without runtime changes.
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
            var arguments = BuildArguments(next, request);
            return ValueTask.FromResult(new AgentChatModelTurn(20,
                new AgentModelDecision(new AgentToolSelection(next.Name, arguments), null),
                $"正在调用「{next.Title}」…"));
        }

        return ValueTask.FromResult(new AgentChatModelTurn(20,
            new AgentModelDecision(null, new AgentRunResult(AgentResultKind.Returned, "CopilotAnswer")),
            ComposeAnswer(request, plan)));
    }

    private static IReadOnlyList<ErpCopilotTool> Plan(string task)
    {
        static ErpCopilotTool Get(string name) => ErpCopilotTools.Find(name)!;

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

    private static JsonElement BuildArguments(ErpCopilotTool tool, AgentChatModelTurnRequest request)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            switch (tool.Name)
            {
                case ErpCopilotTools.RequisitionDraft:
                    writer.WriteString("materialCode", "MAT-STEEL-01");
                    writer.WriteNumber("quantity", 5);
                    writer.WriteNumber("unitPrice", 100);
                    writer.WriteString("notes", $"Copilot 低库存补货：{Trim(request.Context.Task, 120)}");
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

    private static string ComposeAnswer(AgentChatModelTurnRequest request, IReadOnlyList<ErpCopilotTool> plan)
    {
        var text = new StringBuilder();
        text.AppendLine($"已按计划完成 {plan.Count} 步（脚本化模型）。");
        foreach (var tool in plan)
        {
            var message = request.Messages.LastOrDefault(entry =>
                entry.Role == AgentChatMessageRole.Tool
                && entry.RunId == request.Context.Execution.RootRunId
                && string.Equals(entry.ToolName, tool.Name, StringComparison.Ordinal));
            if (message is null)
            {
                continue;
            }

            text.AppendLine($"- {tool.Title}：{Summarize(message.Content)}");
        }

        var rejected = request.Messages.LastOrDefault(entry =>
            entry.Role == AgentChatMessageRole.Tool
            && entry.RunId == request.Context.Execution.RootRunId
            && entry.Content.Contains("ApprovalRejected", StringComparison.Ordinal));
        if (rejected is not null)
        {
            text.AppendLine("高风险写入被审批人驳回，未产生业务草稿。");
        }

        return text.ToString().TrimEnd();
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
