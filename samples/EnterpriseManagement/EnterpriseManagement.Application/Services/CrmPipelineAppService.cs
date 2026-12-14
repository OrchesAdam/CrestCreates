using CrestCreates.Authorization.Abstractions;
using CrestCreates.Data.Abstractions;
using CrestCreates.Domain.Repositories;
using CrestCreates.Domain.Shared.Attributes;
using CrestCreates.Domain.Shared.Exceptions;
using CrestCreates.MultiTenancy.Abstract;
using EnterpriseManagement.Application.Contracts.DTOs;
using EnterpriseManagement.Application.Contracts.Interfaces;
using EnterpriseManagement.Domain.Entities;
using EnterpriseManagement.Domain.Shared.Permissions;

namespace EnterpriseManagement.Application.Services;

/// <summary>
/// P2.2 CRM 销售漏斗：线索资格化/转化与商机输单。PalORM 操作均运行在显式
/// <see cref="OrmProvider.PalORM"/> 帧内；客户存在性校验走 EF 宿主目录（跨 ORM 顺序读，不共享事务）。
/// </summary>
[CrestService]
[CapabilityCompatibilityProjection(
    ContractType = typeof(ICrmPipelineAppService),
    RegistrationMode = HttpProjectionRegistrationMode.ExplicitHost,
    RoutePrefix = "api/crm-pipeline",
    CapabilityIdPrefix = "compat.appservice.crm-pipeline")]
public class CrmPipelineAppService : ICrmPipelineAppService
{
    private readonly ICrmRepository _crm;
    private readonly ICrestRepositoryBase<Customer, Guid> _customers;
    private readonly IUnitOfWorkManager _unitOfWorkManager;
    private readonly IPermissionChecker _permissionChecker;
    private readonly ICurrentTenant _currentTenant;
    private readonly ICurrentUser _currentUser;

    public CrmPipelineAppService(
        ICrmRepository crm,
        ICrestRepositoryBase<Customer, Guid> customers,
        IUnitOfWorkManager unitOfWorkManager,
        IPermissionChecker permissionChecker,
        ICurrentTenant currentTenant,
        ICurrentUser currentUser)
    {
        _crm = crm;
        _customers = customers;
        _unitOfWorkManager = unitOfWorkManager;
        _permissionChecker = permissionChecker;
        _currentTenant = currentTenant;
        _currentUser = currentUser;
    }

    public async Task<CrmLeadDto> CreateLeadAsync(
        CreateCrmLeadRequest input, CancellationToken cancellationToken = default)
    {
        await _permissionChecker.CheckAsync(CrmPermissions.Leads.Create);
        var tenantId = _currentTenant.Id
            ?? throw new InvalidOperationException("A tenant context is required to create CRM leads.");
        var lead = await InPalOrmAsync(
            async ct =>
            {
                var existing = await _crm.GetLeadsAsync(ct);
                if (existing.Any(candidate => string.Equals(candidate.Code, input.Code, StringComparison.Ordinal)))
                    throw new ArgumentException($"Lead code '{input.Code}' already exists.", nameof(input));
                var created = new CrmLead(
                    Guid.NewGuid(),
                    tenantId,
                    input.Code,
                    input.Name,
                    input.Source,
                    input.ContactName,
                    input.ContactPhone,
                    input.OwnerUserId,
                    _currentUser.OrganizationId,
                    _currentUser.Id);
                await _crm.InsertLeadAsync(created, ct);
                return created;
            },
            cancellationToken);
        return MapToDto(lead);
    }

    public async Task<IReadOnlyList<CrmLeadDto>> GetLeadsAsync(CancellationToken cancellationToken = default)
    {
        await _permissionChecker.CheckAsync(CrmPermissions.Leads.Search);
        var leads = await InPalOrmAsync(ct => _crm.GetLeadsAsync(ct), cancellationToken);
        return leads.OrderBy(lead => lead.Code, StringComparer.Ordinal).Select(MapToDto).ToList();
    }

    public async Task<CrmLeadDto?> GetLeadByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await _permissionChecker.CheckAsync(CrmPermissions.Leads.Get);
        var lead = await InPalOrmAsync(ct => _crm.GetLeadAsync(id, ct), cancellationToken);
        return lead is null ? throw new CrestEntityNotFoundException(nameof(CrmLead), id) : MapToDto(lead);
    }

    public async Task<CrmLeadDto> QualifyAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await _permissionChecker.CheckAsync(CrmPermissions.Leads.Qualify);
        var lead = await InPalOrmAsync(
            async ct =>
            {
                var loaded = await _crm.GetLeadAsync(id, ct)
                    ?? throw new CrestEntityNotFoundException(nameof(CrmLead), id);
                loaded.Qualify(_currentUser.Id);
                await _crm.UpdateLeadAsync(loaded, ct);
                return loaded;
            },
            cancellationToken);
        return MapToDto(lead);
    }

    public async Task<CrmLeadDto> DisqualifyAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await _permissionChecker.CheckAsync(CrmPermissions.Leads.Disqualify);
        var lead = await InPalOrmAsync(
            async ct =>
            {
                var loaded = await _crm.GetLeadAsync(id, ct)
                    ?? throw new CrestEntityNotFoundException(nameof(CrmLead), id);
                loaded.Disqualify(_currentUser.Id);
                await _crm.UpdateLeadAsync(loaded, ct);
                return loaded;
            },
            cancellationToken);
        return MapToDto(lead);
    }

    public async Task<CrmOpportunityDto> ConvertAsync(
        Guid id, ConvertCrmLeadRequest input, CancellationToken cancellationToken = default)
    {
        await _permissionChecker.CheckAsync(CrmPermissions.Leads.Convert);
        var tenantId = _currentTenant.Id
            ?? throw new InvalidOperationException("A tenant context is required to convert CRM leads.");
        var customer = await _customers.GetAsync(input.CustomerId, cancellationToken)
            ?? throw new ArgumentException($"Customer '{input.CustomerId}' was not found.", nameof(input));

        var opportunity = await InPalOrmAsync(
            async ct =>
            {
                var lead = await _crm.GetLeadAsync(id, ct)
                    ?? throw new CrestEntityNotFoundException(nameof(CrmLead), id);
                var created = new CrmOpportunity(
                    Guid.NewGuid(),
                    tenantId,
                    "OPP-" + lead.Code,
                    lead.Name,
                    customer.Id,
                    lead.Id,
                    input.EstimatedAmount,
                    lead.OwnerUserId,
                    _currentUser.OrganizationId,
                    _currentUser.Id);
                lead.MarkConverted(created.Id, _currentUser.Id);
                await _crm.InsertOpportunityAsync(created, ct);
                await _crm.UpdateLeadAsync(lead, ct);
                return created;
            },
            cancellationToken);
        return MapToDto(opportunity);
    }

    public async Task<IReadOnlyList<CrmOpportunityDto>> GetOpportunitiesAsync(
        Guid? customerId, CancellationToken cancellationToken = default)
    {
        await _permissionChecker.CheckAsync(CrmPermissions.Opportunities.Search);
        var opportunities = await InPalOrmAsync(ct => _crm.GetOpportunitiesAsync(ct), cancellationToken);
        return opportunities
            .Where(opportunity => customerId is null || opportunity.CustomerId == customerId)
            .OrderBy(opportunity => opportunity.Code, StringComparer.Ordinal)
            .Select(MapToDto)
            .ToList();
    }

    public async Task<CrmOpportunityDto?> GetOpportunityByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await _permissionChecker.CheckAsync(CrmPermissions.Opportunities.Get);
        var opportunity = await InPalOrmAsync(ct => _crm.GetOpportunityAsync(id, ct), cancellationToken);
        return opportunity is null
            ? throw new CrestEntityNotFoundException(nameof(CrmOpportunity), id)
            : MapToDto(opportunity);
    }

    public async Task<CrmOpportunityDto> LoseOpportunityAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await _permissionChecker.CheckAsync(CrmPermissions.Opportunities.Lose);
        var opportunity = await InPalOrmAsync(
            async ct =>
            {
                var loaded = await _crm.GetOpportunityAsync(id, ct)
                    ?? throw new CrestEntityNotFoundException(nameof(CrmOpportunity), id);
                loaded.MarkLost(_currentUser.Id);
                await _crm.UpdateOpportunityAsync(loaded, ct);
                return loaded;
            },
            cancellationToken);
        return MapToDto(opportunity);
    }

    private Task<T> InPalOrmAsync<T>(
        Func<CancellationToken, Task<T>> action, CancellationToken cancellationToken)
        => _unitOfWorkManager.ExecuteAsync(
            action,
            new UnitOfWorkOptions { Provider = OrmProvider.PalORM },
            cancellationToken);

    internal static CrmLeadDto MapToDto(CrmLead lead) => new()
    {
        Id = lead.Id,
        TenantId = lead.TenantId,
        Code = lead.Code,
        Name = lead.Name,
        Source = lead.Source,
        ContactName = lead.ContactName,
        ContactPhone = lead.ContactPhone,
        OwnerUserId = lead.OwnerUserId,
        Status = lead.Status,
        OpportunityId = lead.OpportunityId,
        OrganizationId = lead.OrganizationId,
        CreationTime = lead.CreationTime,
        CreatorId = lead.CreatorId,
        LastModificationTime = lead.LastModificationTime,
        LastModifierId = lead.LastModifierId,
        ConcurrencyStamp = lead.ConcurrencyStamp
    };

    internal static CrmOpportunityDto MapToDto(CrmOpportunity opportunity) => new()
    {
        Id = opportunity.Id,
        TenantId = opportunity.TenantId,
        Code = opportunity.Code,
        Name = opportunity.Name,
        CustomerId = opportunity.CustomerId,
        LeadId = opportunity.LeadId,
        EstimatedAmount = opportunity.EstimatedAmount,
        OwnerUserId = opportunity.OwnerUserId,
        Status = opportunity.Status,
        OrganizationId = opportunity.OrganizationId,
        CreationTime = opportunity.CreationTime,
        CreatorId = opportunity.CreatorId,
        LastModificationTime = opportunity.LastModificationTime,
        LastModifierId = opportunity.LastModifierId,
        ConcurrencyStamp = opportunity.ConcurrencyStamp
    };
}
