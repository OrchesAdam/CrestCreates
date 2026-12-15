using System.Text.Json;
using CrestCreates.Agent.Memory.Abstractions;
using CrestCreates.Agent.Memory.CanonicalHashing;
using CrestCreates.Agent.Orchestration;
using CrestCreates.Platform.Agent.Runtime;

namespace EnterpriseManagement.Web.Agent;

/// <summary>
/// P3.4 session memory over the framework Agent Memory runtime: every finished run records one
/// deterministic memory item (tool outcomes + result) under the session tag, and the next turn
/// recalls the latest items as context. Memory content never carries raw tool payloads, only
/// codes and business references, and the memory identity is derived from the run ID so a
/// replay cannot duplicate it.
/// </summary>
public sealed class ErpCopilotMemory(
    IAgentMemoryRetriever retriever,
    IAgentMemoryStore store,
    AgentMemoryCanonicalHashProjector hashes,
    TimeProvider clock) : IAgentChatMemory
{
    private const string CopilotTag = "erp-copilot";
    private const int MaxContentLength = 500;
    private const int MaxRememberedTools = 6;

    public async ValueTask<IReadOnlyList<string>> RecallAsync(
        AgentChatSessionRecord session, string task, CancellationToken cancellationToken)
    {
        var pack = await retriever.RecallAsync(
            new AgentMemoryQuery
            {
                TenantId = session.TenantId,
                Tags = [SessionTag(session.Id)],
                MaxCount = 3,
                CharacterBudget = 1200
            },
            cancellationToken).ConfigureAwait(false);
        return pack.Memories.Select(memory => memory.Content).ToArray();
    }

    public async ValueTask RememberAsync(
        AgentChatSessionRecord session,
        Guid runId,
        AgentRunResult result,
        IReadOnlyList<AgentChatMessageRecord> messages,
        CancellationToken cancellationToken)
    {
        var userMessage = messages.LastOrDefault(message =>
            message.RunId == runId && message.Role == AgentChatMessageRole.User);
        var tools = messages
            .Where(message => message.RunId == runId
                              && message.Role == AgentChatMessageRole.Tool
                              && message.ToolName is not null)
            .Take(MaxRememberedTools)
            .Select(Summarize)
            .ToArray();
        var content = Trim(
            $"运行「{Trim(userMessage?.Content ?? session.Title, 60)}」："
            + (tools.Length == 0 ? "无工具调用" : string.Join("；", tools))
            + $" → {result.Kind}/{result.Code}",
            MaxContentLength);
        var sourceRefs = new[]
        {
            new AgentContextSourceRef
            {
                SourceKind = AgentSourceKind.TaskRecord,
                TenantId = session.TenantId,
                SourceId = runId.ToString("D"),
                CorrelationId = session.Id.ToString("D")
            }
        };
        await store.SaveMemoryAsync(
            new AgentMemoryItem
            {
                MemoryId = $"erp-copilot:{runId:D}",
                TenantId = session.TenantId,
                Kind = AgentMemoryKind.WorkflowHint,
                Content = content,
                CanonicalContentHash = hashes.ComputeContentHash(session.TenantId, sourceRefs, content),
                PromotedAt = clock.GetUtcNow(),
                Confidence = AgentMemoryConfidence.Medium,
                Tags = [CopilotTag, SessionTag(session.Id), $"user:{session.OwnerId}"],
                SourceRefs = sourceRefs
            },
            cancellationToken).ConfigureAwait(false);
    }

    private static string SessionTag(Guid sessionId) => $"erp-copilot:session:{sessionId:D}";

    private static string Summarize(AgentChatMessageRecord message)
    {
        try
        {
            using var document = JsonDocument.Parse(message.Content);
            var root = document.RootElement;
            var code = root.TryGetProperty("code", out var codeElement) ? codeElement.GetString() : null;
            var reference = string.Empty;
            if (root.TryGetProperty("output", out var output) && output.ValueKind == JsonValueKind.Object)
            {
                if (output.TryGetProperty("requisitionNumber", out var number))
                {
                    reference = $" {number.GetString()}";
                }
                else if (output.TryGetProperty("announcementId", out var announcement))
                {
                    reference = $" {announcement.GetString()}";
                }
                else if (output.TryGetProperty("count", out var count) && count.TryGetInt32(out var value))
                {
                    reference = $" count={value}";
                }
            }

            return $"{message.ToolName}:{code}{reference}";
        }
        catch (JsonException)
        {
            return $"{message.ToolName}:{Trim(message.Content, 60)}";
        }
    }

    private static string Trim(string value, int maxLength)
        => value.Length <= maxLength ? value : value[..maxLength];
}
