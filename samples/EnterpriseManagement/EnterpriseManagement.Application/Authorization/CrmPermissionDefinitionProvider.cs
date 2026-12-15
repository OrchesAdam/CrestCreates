using CrestCreates.Authorization.Abstractions;
using EnterpriseManagement.Domain.Shared.Permissions;

namespace EnterpriseManagement.Application.Authorization;

/// <summary>P2.2：CRM 模块权限目录组。</summary>
public sealed class CrmPermissionDefinitionProvider : IPermissionDefinitionProvider
{
    public void Define(IPermissionDefinitionContext context)
    {
        var crm = context.GetGroupOrNull(CrmPermissions.CrmGroup)
                  ?? context.AddGroup(CrmPermissions.CrmGroup, "CRM 客户关系");

        var lead = CrmPermissions.Leads.Default;
        crm.AddPermission(lead + ".Create", "创建线索");
        crm.AddPermission(lead + ".Get", "查看线索");
        crm.AddPermission(lead + ".Search", "查询线索列表");
        crm.AddPermission(lead + ".Qualify", "线索合格");
        crm.AddPermission(lead + ".Disqualify", "线索淘汰");
        crm.AddPermission(lead + ".Convert", "线索转化商机");

        var opportunity = CrmPermissions.Opportunities.Default;
        crm.AddPermission(opportunity + ".Get", "查看商机");
        crm.AddPermission(opportunity + ".Search", "查询商机列表");
        crm.AddPermission(opportunity + ".Lose", "商机输单");

        var quote = CrmPermissions.Quotes.Default;
        crm.AddPermission(quote + ".Create", "创建报价");
        crm.AddPermission(quote + ".Get", "查看报价");
        crm.AddPermission(quote + ".Search", "查询报价列表");
        crm.AddPermission(quote + ".Submit", "提交报价");
        crm.AddPermission(quote + ".Accept", "接受报价");
        crm.AddPermission(quote + ".Reject", "拒绝报价");

        var contract = CrmPermissions.Contracts.Default;
        crm.AddPermission(contract + ".Create", "创建合同");
        crm.AddPermission(contract + ".Get", "查看合同");
        crm.AddPermission(contract + ".Search", "查询合同列表");
        crm.AddPermission(contract + ".Activate", "合同生效");
        crm.AddPermission(contract + ".Terminate", "合同终止");

        crm.AddPermission(CrmPermissions.Customer360.Get, "查看客户 360");
    }
}
