using CrestCreates.Domain.Shared.Attributes;
using EnterpriseManagement.Application.Contracts.DTOs;
using EnterpriseManagement.Domain.Shared.Permissions;

namespace EnterpriseManagement.Application.Contracts.Interfaces;

/// <summary>客户 360：客户档案 + CRM 机会/报价/合同聚合视图。</summary>
public interface ICrmCustomer360AppService
{
    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Get,
        Route = "{customerId}",
        Kind = HttpProjectionOperationKind.Query,
        Permissions = new[] { CrmPermissions.Customer360.Get })]
    Task<CrmCustomer360Dto?> GetAsync(Guid customerId, CancellationToken cancellationToken = default);
}
