using CrestCreates.Authorization.Abstractions;
using CrestCreates.Data.Abstractions;
using CrestCreates.Domain.Repositories;
using CrestCreates.Domain.Shared.Attributes;
using CrestCreates.Domain.Shared.Exceptions;
using EnterpriseManagement.Application.Contracts.DTOs;
using EnterpriseManagement.Application.Contracts.Interfaces;
using EnterpriseManagement.Domain.Entities;
using EnterpriseManagement.Domain.Shared.Permissions;

namespace EnterpriseManagement.Application.Services;

/// <summary>
/// 客户 360 读模型：客户档案经 EF 宿主目录读取（身份/主数据真相），
/// 机会/报价/合同经 PalORM 业务帧读取；两帧顺序执行、不共享事务。
/// </summary>
[CrestService]
[CapabilityCompatibilityProjection(
    ContractType = typeof(ICrmCustomer360AppService),
    RegistrationMode = HttpProjectionRegistrationMode.ExplicitHost,
    RoutePrefix = "api/crm-customer360",
    CapabilityIdPrefix = "compat.appservice.crm-customer360")]
public class CrmCustomer360AppService : ICrmCustomer360AppService
{
    private readonly ICrmRepository _crm;
    private readonly ICrestRepositoryBase<Customer, Guid> _customers;
    private readonly IUnitOfWorkManager _unitOfWorkManager;
    private readonly IPermissionChecker _permissionChecker;

    public CrmCustomer360AppService(
        ICrmRepository crm,
        ICrestRepositoryBase<Customer, Guid> customers,
        IUnitOfWorkManager unitOfWorkManager,
        IPermissionChecker permissionChecker)
    {
        _crm = crm;
        _customers = customers;
        _unitOfWorkManager = unitOfWorkManager;
        _permissionChecker = permissionChecker;
    }

    public async Task<CrmCustomer360Dto?> GetAsync(Guid customerId, CancellationToken cancellationToken = default)
    {
        await _permissionChecker.CheckAsync(CrmPermissions.Customer360.Get);
        var customer = await _customers.GetAsync(customerId, cancellationToken)
            ?? throw new CrestEntityNotFoundException(nameof(Customer), customerId);

        var opportunities = await _unitOfWorkManager.ExecuteAsync(
            ct => _crm.GetOpportunitiesAsync(ct),
            new UnitOfWorkOptions { Provider = OrmProvider.PalORM },
            cancellationToken);
        var customerOpportunities = opportunities
            .Where(opportunity => opportunity.CustomerId == customerId)
            .OrderBy(opportunity => opportunity.Code, StringComparer.Ordinal)
            .ToList();
        var opportunityIds = customerOpportunities.Select(opportunity => opportunity.Id).ToHashSet();

        var quotes = await _unitOfWorkManager.ExecuteAsync(
            ct => _crm.GetQuotesAsync(ct),
            new UnitOfWorkOptions { Provider = OrmProvider.PalORM },
            cancellationToken);
        var contracts = await _unitOfWorkManager.ExecuteAsync(
            ct => _crm.GetContractsAsync(ct),
            new UnitOfWorkOptions { Provider = OrmProvider.PalORM },
            cancellationToken);

        return new CrmCustomer360Dto
        {
            CustomerId = customer.Id,
            Code = customer.Code,
            Name = customer.Name,
            ContactName = customer.ContactName,
            Phone = customer.Phone,
            Email = customer.Email,
            CreditLimit = customer.CreditLimit,
            OwnerUserId = customer.OwnerUserId,
            Opportunities = customerOpportunities.Select(CrmPipelineAppService.MapToDto).ToList(),
            Quotes = quotes
                .Where(quote => opportunityIds.Contains(quote.OpportunityId))
                .OrderBy(quote => quote.QuoteNumber, StringComparer.Ordinal)
                .Select(CrmSalesAppService.MapToDto)
                .ToList(),
            Contracts = contracts
                .Where(contract => opportunityIds.Contains(contract.OpportunityId))
                .OrderBy(contract => contract.ContractNumber, StringComparer.Ordinal)
                .Select(CrmSalesAppService.MapToDto)
                .ToList()
        };
    }
}
