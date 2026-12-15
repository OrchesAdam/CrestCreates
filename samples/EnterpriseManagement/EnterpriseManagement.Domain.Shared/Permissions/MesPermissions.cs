namespace EnterpriseManagement.Domain.Shared.Permissions;

/// <summary>MES 模块权限目录：新模块（PalORM 路线）的权限命名锚点。</summary>
public static class MesPermissions
{
    public const string ProductionGroup = "MesProduction";

    public static class ProductionOrders
    {
        public const string Default = "MesProductionOrder";
        public const string Create = Default + ".Create";
        public const string Get = Default + ".Get";
        public const string Search = Default + ".Search";
        public const string Update = Default + ".Update";
        public const string Delete = Default + ".Delete";
        public const string Release = Default + ".Release";
        public const string Start = Default + ".Start";
        public const string Complete = Default + ".Complete";
    }

    public static class WorkOrders
    {
        public const string Default = "MesWorkOrder";
        public const string Create = Default + ".Create";
        public const string Get = Default + ".Get";
        public const string Search = Default + ".Search";
        public const string Start = Default + ".Start";
        public const string Report = Default + ".Report";
        public const string Complete = Default + ".Complete";
    }
}
