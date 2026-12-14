namespace CrestCreates.Platform.Agent.Contracts;

/// <summary>Permission catalog of the framework Agent chat runtime (P3.1).</summary>
public static class AgentChatPermissions
{
    public const string GroupName = "AgentChat";

    public const string SessionCreate = "AgentChat.SessionCreate";
    public const string SessionSearch = "AgentChat.SessionSearch";
    public const string SessionUse = "AgentChat.SessionUse";
    public const string ApprovalSearch = "AgentChat.ApprovalSearch";
    public const string ApprovalDecide = "AgentChat.ApprovalDecide";
}
