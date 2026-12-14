using CrestCreates.Authorization.Abstractions;
using EnterpriseManagement.Domain.Shared.Permissions;

namespace EnterpriseManagement.Application.Authorization;

/// <summary>P1.6：新模块（MES，PalORM 路线）的权限目录组。</summary>
public sealed class MesPermissionDefinitionProvider : IPermissionDefinitionProvider
{
    public void Define(IPermissionDefinitionContext context)
    {
        var production = context.GetGroupOrNull(MesPermissions.ProductionGroup)
                         ?? context.AddGroup(MesPermissions.ProductionGroup, "MES 生产");
        var prefix = MesPermissions.ProductionOrders.Default;
        production.AddPermission(prefix + ".Create", "创建生产订单");
        production.AddPermission(prefix + ".Get", "查看生产订单");
        production.AddPermission(prefix + ".Search", "查询生产订单列表");
        production.AddPermission(prefix + ".Update", "更新生产订单");
        production.AddPermission(prefix + ".Delete", "删除生产订单");
        production.AddPermission(prefix + ".Release", "下达生产订单");
        production.AddPermission(prefix + ".Start", "开工生产订单");
        production.AddPermission(prefix + ".Complete", "完工生产订单");

        var workOrderPrefix = MesPermissions.WorkOrders.Default;
        production.AddPermission(workOrderPrefix + ".Create", "创建工单");
        production.AddPermission(workOrderPrefix + ".Get", "查看工单与报工记录");
        production.AddPermission(workOrderPrefix + ".Search", "查询工单列表");
        production.AddPermission(workOrderPrefix + ".Start", "开工工单");
        production.AddPermission(workOrderPrefix + ".Report", "工序报工");
        production.AddPermission(workOrderPrefix + ".Complete", "完工工单");
    }
}
