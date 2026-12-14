using CrestCreates.Authorization.Abstractions;
using EnterpriseManagement.Domain.Shared.Permissions;

namespace EnterpriseManagement.Application.Authorization;

/// <summary>P2.3：OA 办公权限目录组。</summary>
public sealed class OaPermissionDefinitionProvider : IPermissionDefinitionProvider
{
    public void Define(IPermissionDefinitionContext context)
    {
        var oa = context.GetGroupOrNull(OaPermissions.OaGroup)
                 ?? context.AddGroup(OaPermissions.OaGroup, "OA 办公");

        var announcement = OaPermissions.Announcements.Default;
        oa.AddPermission(announcement + ".Create", "创建公告");
        oa.AddPermission(announcement + ".Get", "查看公告");
        oa.AddPermission(announcement + ".Search", "查询公告列表");
        oa.AddPermission(announcement + ".Update", "编辑公告");
        oa.AddPermission(announcement + ".Delete", "删除公告");
        oa.AddPermission(announcement + ".Publish", "发布公告");
        oa.AddPermission(announcement + ".Withdraw", "撤回公告");

        var leave = OaPermissions.LeaveRequests.Default;
        oa.AddPermission(leave + ".Create", "创建请假单");
        oa.AddPermission(leave + ".Get", "查看请假单");
        oa.AddPermission(leave + ".Search", "查询请假单列表");
        oa.AddPermission(leave + ".Submit", "提交请假审批");

        var expense = OaPermissions.ExpenseClaims.Default;
        oa.AddPermission(expense + ".Create", "创建报销单");
        oa.AddPermission(expense + ".Get", "查看报销单");
        oa.AddPermission(expense + ".Search", "查询报销单列表");
        oa.AddPermission(expense + ".Submit", "提交报销审批");
    }
}
