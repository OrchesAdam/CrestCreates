using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using CrestCreates.Platform.Agent.Runtime;
using EnterpriseManagement.Domain.Shared.AgentCopilot;

namespace EnterpriseManagement.Web.Agent;

/// <summary>
/// High-risk write tools of the Copilot catalog suspend the run and require a HumanTask
/// approval; read-only tools execute immediately.
/// </summary>
public sealed class ErpCopilotApprovalPolicy : IAgentChatApprovalPolicy
{
    private const int MaxArgumentsLength = 400;

    public ValueTask<AgentChatApprovalRequest?> EvaluateAsync(
        AgentChatApprovalEvaluation evaluation, CancellationToken cancellationToken)
    {
        var tool = ErpCopilotTools.Find(evaluation.Selection.Name);
        if (tool is null || !tool.RequiresApproval)
        {
            return ValueTask.FromResult<AgentChatApprovalRequest?>(null);
        }

        var arguments = evaluation.Selection.Arguments is { } element
            ? ToDisplayJson(element)
            : "{}";
        if (arguments.Length > MaxArgumentsLength)
        {
            arguments = arguments[..MaxArgumentsLength];
        }

        return ValueTask.FromResult<AgentChatApprovalRequest?>(new AgentChatApprovalRequest(
            $"Agent 请求执行「{tool.Title}」",
            $"工具 {tool.Name} 属高风险写操作，参数：{arguments}。审批通过后由 Agent 继续执行。"));
    }

    // The model writes arguments with the default encoder, which escapes non-ASCII characters;
    // decode them for the human-readable approval summary.
    private static string ToDisplayJson(JsonElement element)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream,
                   new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            element.WriteTo(writer);
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }
}
