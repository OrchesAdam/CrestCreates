using System.Text.Json;
using System.Text.Json.Serialization;
using CrestCreates.Platform.Agent.Contracts;

namespace CrestCreates.Platform.Agent.Runtime;

/// <summary>SSE event names shared with the UI. Payloads are the corresponding DTOs as JSON.</summary>
internal static class AgentChatEventTypes
{
    public const string MessageAdded = "message.added";
    public const string RunStarted = "run.started";
    public const string RunCompleted = "run.completed";
    public const string RunFailed = "run.failed";
    public const string RunCancelled = "run.cancelled";
    public const string ApprovalRequired = "approval.required";
    public const string ApprovalDecided = "approval.decided";
    public const string SessionUpdated = "session.updated";
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(AgentChatSessionDto))]
[JsonSerializable(typeof(AgentChatMessageDto))]
[JsonSerializable(typeof(AgentChatRunDto))]
[JsonSerializable(typeof(AgentChatApprovalDto))]
[JsonSerializable(typeof(AgentChatSessionDetailDto))]
internal sealed partial class AgentChatJsonContext : JsonSerializerContext;

internal static class AgentChatEvents
{
    public static void PublishMessage(
        AgentChatEventHub hub, Guid sessionId, AgentChatMessageDto message, TimeProvider clock)
        => hub.Publish(sessionId, new AgentChatEvent(AgentChatEventTypes.MessageAdded,
            JsonSerializer.Serialize(message, AgentChatJsonContext.Default.AgentChatMessageDto),
            clock.GetUtcNow()));

    public static void PublishSession(
        AgentChatEventHub hub, Guid sessionId, AgentChatSessionDto session, TimeProvider clock)
        => hub.Publish(sessionId, new AgentChatEvent(AgentChatEventTypes.SessionUpdated,
            JsonSerializer.Serialize(session, AgentChatJsonContext.Default.AgentChatSessionDto),
            clock.GetUtcNow()));

    public static void PublishRun(
        AgentChatEventHub hub, Guid sessionId, string type, AgentChatRunDto run, TimeProvider clock)
        => hub.Publish(sessionId, new AgentChatEvent(type,
            JsonSerializer.Serialize(run, AgentChatJsonContext.Default.AgentChatRunDto),
            clock.GetUtcNow()));

    public static void PublishApproval(
        AgentChatEventHub hub, Guid sessionId, string type, AgentChatApprovalDto approval, TimeProvider clock)
        => hub.Publish(sessionId, new AgentChatEvent(type,
            JsonSerializer.Serialize(approval, AgentChatJsonContext.Default.AgentChatApprovalDto),
            clock.GetUtcNow()));
}
