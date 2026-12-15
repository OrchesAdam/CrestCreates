namespace EnterpriseManagement.Domain.Shared.Permissions;

/// <summary>OA 办公权限目录（PalORM 路线，P2.3）。审批决策复用 HumanTask.* 权限。</summary>
public static class OaPermissions
{
    public const string OaGroup = "Oa";

    public static class Announcements
    {
        public const string Default = "OaAnnouncement";
        public const string Create = Default + ".Create";
        public const string Get = Default + ".Get";
        public const string Search = Default + ".Search";
        public const string Update = Default + ".Update";
        public const string Delete = Default + ".Delete";
        public const string Publish = Default + ".Publish";
        public const string Withdraw = Default + ".Withdraw";
    }

    public static class LeaveRequests
    {
        public const string Default = "OaLeaveRequest";
        public const string Create = Default + ".Create";
        public const string Get = Default + ".Get";
        public const string Search = Default + ".Search";
        public const string Submit = Default + ".Submit";
    }

    public static class ExpenseClaims
    {
        public const string Default = "OaExpenseClaim";
        public const string Create = Default + ".Create";
        public const string Get = Default + ".Get";
        public const string Search = Default + ".Search";
        public const string Submit = Default + ".Submit";
    }
}
