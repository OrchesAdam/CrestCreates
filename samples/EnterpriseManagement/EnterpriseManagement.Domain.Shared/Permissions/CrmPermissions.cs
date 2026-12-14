namespace EnterpriseManagement.Domain.Shared.Permissions;

/// <summary>CRM 模块权限目录（PalORM 路线，P2.2）。</summary>
public static class CrmPermissions
{
    public const string CrmGroup = "Crm";

    public static class Leads
    {
        public const string Default = "CrmLead";
        public const string Create = Default + ".Create";
        public const string Get = Default + ".Get";
        public const string Search = Default + ".Search";
        public const string Qualify = Default + ".Qualify";
        public const string Disqualify = Default + ".Disqualify";
        public const string Convert = Default + ".Convert";
    }

    public static class Opportunities
    {
        public const string Default = "CrmOpportunity";
        public const string Get = Default + ".Get";
        public const string Search = Default + ".Search";
        public const string Lose = Default + ".Lose";
    }

    public static class Quotes
    {
        public const string Default = "CrmQuote";
        public const string Create = Default + ".Create";
        public const string Get = Default + ".Get";
        public const string Search = Default + ".Search";
        public const string Submit = Default + ".Submit";
        public const string Accept = Default + ".Accept";
        public const string Reject = Default + ".Reject";
    }

    public static class Contracts
    {
        public const string Default = "CrmContract";
        public const string Create = Default + ".Create";
        public const string Get = Default + ".Get";
        public const string Search = Default + ".Search";
        public const string Activate = Default + ".Activate";
        public const string Terminate = Default + ".Terminate";
    }

    public static class Customer360
    {
        public const string Get = "CrmCustomer360.Get";
    }
}
