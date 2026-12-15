using CrestCreates.Authorization.Abstractions;
using CrestCreates.Platform.Agent.Contracts;

namespace CrestCreates.Platform.Agent;

public sealed class AgentChatPermissionDefinitionProvider : IPermissionDefinitionProvider
{
    public void Define(IPermissionDefinitionContext context)
    {
        var group = context.GetGroupOrNull(AgentChatPermissions.GroupName)
                    ?? context.AddGroup(AgentChatPermissions.GroupName, "Agent chat runtime");
        group.AddPermission(AgentChatPermissions.SessionCreate, "Create agent chat sessions");
        group.AddPermission(AgentChatPermissions.SessionSearch, "Read own agent chat sessions and events");
        group.AddPermission(AgentChatPermissions.SessionUse, "Send messages and cancel runs");
        group.AddPermission(AgentChatPermissions.ApprovalSearch, "Read pending agent tool approvals");
        group.AddPermission(AgentChatPermissions.ApprovalDecide, "Decide agent tool approvals");
    }
}
