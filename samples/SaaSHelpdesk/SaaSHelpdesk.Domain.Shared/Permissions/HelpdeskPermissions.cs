namespace SaaSHelpdesk.Domain.Shared.Permissions;

public static class HelpdeskPermissions
{
    public static class Tickets
    {
        public const string Default = "Ticket";
        public const string Create = Default + ".Create";
        public const string Get = Default + ".Get";
        public const string Search = Default + ".Search";
        public const string Update = Default + ".Update";
        public const string Delete = Default + ".Delete";
    }

    public static class Customers
    {
        public const string Default = "Customer";
        public const string Create = Default + ".Create";
        public const string Get = Default + ".Get";
        public const string Search = Default + ".Search";
        public const string Update = Default + ".Update";
        public const string Delete = Default + ".Delete";
    }

    public static class Categories
    {
        public const string Default = "Category";
        public const string Create = Default + ".Create";
        public const string Get = Default + ".Get";
        public const string Search = Default + ".Search";
        public const string Update = Default + ".Update";
        public const string Delete = Default + ".Delete";
    }

    public static class KnowledgeBase
    {
        public const string Default = "KnowledgeBase";
        public const string Create = Default + ".Create";
        public const string Get = Default + ".Get";
        public const string Search = Default + ".Search";
        public const string Update = Default + ".Update";
        public const string Delete = Default + ".Delete";
        public const string Publish = Default + ".Publish";
    }

    public static class SLAPolicies
    {
        public const string Default = "SLAPolicy";
        public const string Create = Default + ".Create";
        public const string Get = Default + ".Get";
        public const string Search = Default + ".Search";
        public const string Update = Default + ".Update";
        public const string Delete = Default + ".Delete";
    }

    public static class Dashboard
    {
        public const string Search = "Dashboard.Search";
    }

    public static class Agents
    {
        public const string Create = "Agent.Create";
        public const string Get = "Agent.Get";
        public const string Update = "Agent.Update";
    }

    public static class CustomerPortal
    {
        public const string Create = "CustomerPortal.Create";
        public const string Search = "CustomerPortal.Search";
        public const string RoleName = "Customers";
        public const string ApiKeyProviderName = "CustomerApiKey";
        public const string ApiKeyRoleName = "CustomerPortal.ApiKey";
        public const string ApiKeyGrantRoleName = "CustomerApiKey:CustomerPortal.ApiKey";
    }

    public static readonly IReadOnlyList<string> AdministratorPermissions =
    [
        Tickets.Create, Tickets.Get, Tickets.Search, Tickets.Update, Tickets.Delete,
        Customers.Create, Customers.Get, Customers.Search, Customers.Update, Customers.Delete,
        Categories.Create, Categories.Get, Categories.Search, Categories.Update, Categories.Delete,
        KnowledgeBase.Create, KnowledgeBase.Get, KnowledgeBase.Search, KnowledgeBase.Update,
        KnowledgeBase.Delete, KnowledgeBase.Publish,
        SLAPolicies.Create, SLAPolicies.Get, SLAPolicies.Search, SLAPolicies.Update, SLAPolicies.Delete,
        Dashboard.Search,
        Agents.Create, Agents.Get, Agents.Update,
    ];
}
