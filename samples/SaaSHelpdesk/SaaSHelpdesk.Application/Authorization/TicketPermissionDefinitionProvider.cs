using CrestCreates.Authorization.Abstractions;
using SaaSHelpdesk.Domain.Shared.Permissions;

namespace SaaSHelpdesk.Application.Authorization;

public sealed class HelpdeskPermissionDefinitionProvider : IPermissionDefinitionProvider
{
    public void Define(IPermissionDefinitionContext context)
    {
        AddGroup(context, HelpdeskPermissions.Tickets.Default, "Tickets",
            HelpdeskPermissions.Tickets.Create, HelpdeskPermissions.Tickets.Get,
            HelpdeskPermissions.Tickets.Search, HelpdeskPermissions.Tickets.Update,
            HelpdeskPermissions.Tickets.Delete);
        AddGroup(context, HelpdeskPermissions.Customers.Default, "Customers",
            HelpdeskPermissions.Customers.Create, HelpdeskPermissions.Customers.Get,
            HelpdeskPermissions.Customers.Search, HelpdeskPermissions.Customers.Update,
            HelpdeskPermissions.Customers.Delete);
        AddGroup(context, HelpdeskPermissions.Categories.Default, "Categories",
            HelpdeskPermissions.Categories.Create, HelpdeskPermissions.Categories.Get,
            HelpdeskPermissions.Categories.Search, HelpdeskPermissions.Categories.Update,
            HelpdeskPermissions.Categories.Delete);
        AddGroup(context, HelpdeskPermissions.KnowledgeBase.Default, "Knowledge base",
            HelpdeskPermissions.KnowledgeBase.Create, HelpdeskPermissions.KnowledgeBase.Get,
            HelpdeskPermissions.KnowledgeBase.Search, HelpdeskPermissions.KnowledgeBase.Update,
            HelpdeskPermissions.KnowledgeBase.Delete, HelpdeskPermissions.KnowledgeBase.Publish);
        AddGroup(context, HelpdeskPermissions.SLAPolicies.Default, "SLA policies",
            HelpdeskPermissions.SLAPolicies.Create, HelpdeskPermissions.SLAPolicies.Get,
            HelpdeskPermissions.SLAPolicies.Search, HelpdeskPermissions.SLAPolicies.Update,
            HelpdeskPermissions.SLAPolicies.Delete);
        AddGroup(context, "Dashboard", "Dashboard", HelpdeskPermissions.Dashboard.Search);
        AddGroup(context, "Agent", "Agents", HelpdeskPermissions.Agents.Create,
            HelpdeskPermissions.Agents.Get, HelpdeskPermissions.Agents.Update);
        AddGroup(context, "CustomerPortal", "Customer portal", HelpdeskPermissions.CustomerPortal.Create,
            HelpdeskPermissions.CustomerPortal.Search);
    }

    private static void AddGroup(
        IPermissionDefinitionContext context,
        string name,
        string displayName,
        params string[] permissions)
    {
        var group = context.GetGroupOrNull(name) ?? context.AddGroup(name, displayName);
        foreach (var permission in permissions)
        {
            group.AddPermission(permission, permission);
        }
    }
}
