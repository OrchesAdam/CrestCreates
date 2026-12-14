using CrestCreates.Authorization.Abstractions;
using CrestCreates.Data.Abstractions;
using CrestCreates.Domain.Shared.Attributes;
using CrestCreates.Domain.Shared.Exceptions;
using CrestCreates.MultiTenancy.Abstract;
using EnterpriseManagement.Application.Contracts.DTOs;
using EnterpriseManagement.Application.Contracts.Integration;
using EnterpriseManagement.Application.Contracts.Interfaces;
using EnterpriseManagement.Application.Events;
using EnterpriseManagement.Domain.Entities;
using EnterpriseManagement.Domain.Shared.Enums;
using EnterpriseManagement.Domain.Shared.Permissions;

namespace EnterpriseManagement.Application.Services;

/// <summary>
/// P2.2 CRM 商务单据：报价流转与合同生效。合同只能由 Accepted 报价生成；
/// 合同生效（Activate）在同一 PalORM 帧内把商机置为 Won。
/// </summary>
[CrestService]
[CapabilityCompatibilityProjection(
    ContractType = typeof(ICrmSalesAppService),
    RegistrationMode = HttpProjectionRegistrationMode.ExplicitHost,
    RoutePrefix = "api/crm-sales",
    CapabilityIdPrefix = "compat.appservice.crm-sales")]
public class CrmSalesAppService : ICrmSalesAppService
{
    private readonly ICrmRepository _crm;
    private readonly IUnitOfWorkManager _unitOfWorkManager;
    private readonly IPermissionChecker _permissionChecker;
    private readonly ICurrentTenant _currentTenant;
    private readonly ICurrentUser _currentUser;
    private readonly ErpIntegrationOutbox _outbox;

    public CrmSalesAppService(
        ICrmRepository crm,
        IUnitOfWorkManager unitOfWorkManager,
        IPermissionChecker permissionChecker,
        ICurrentTenant currentTenant,
        ICurrentUser currentUser,
        ErpIntegrationOutbox outbox)
    {
        _crm = crm;
        _unitOfWorkManager = unitOfWorkManager;
        _permissionChecker = permissionChecker;
        _currentTenant = currentTenant;
        _currentUser = currentUser;
        _outbox = outbox;
    }

    public async Task<CrmQuoteDto> CreateQuoteAsync(
        CreateCrmQuoteRequest input, CancellationToken cancellationToken = default)
    {
        await _permissionChecker.CheckAsync(CrmPermissions.Quotes.Create);
        var tenantId = _currentTenant.Id
            ?? throw new InvalidOperationException("A tenant context is required to create CRM quotes.");
        var quote = await InPalOrmAsync(
            async ct =>
            {
                _ = await _crm.GetOpportunityAsync(input.OpportunityId, ct)
                    ?? throw new CrestEntityNotFoundException(nameof(CrmOpportunity), input.OpportunityId);
                var existing = await _crm.GetQuotesAsync(ct);
                if (existing.Any(candidate =>
                        string.Equals(candidate.QuoteNumber, input.QuoteNumber, StringComparison.Ordinal)))
                    throw new ArgumentException($"Quote number '{input.QuoteNumber}' already exists.", nameof(input));
                var created = new CrmQuote(
                    Guid.NewGuid(),
                    tenantId,
                    input.QuoteNumber,
                    input.OpportunityId,
                    input.Amount,
                    input.ValidUntil,
                    _currentUser.OrganizationId,
                    _currentUser.Id);
                await _crm.InsertQuoteAsync(created, ct);
                return created;
            },
            cancellationToken);
        return MapToDto(quote);
    }

    public async Task<IReadOnlyList<CrmQuoteDto>> GetQuotesAsync(
        Guid? opportunityId, CancellationToken cancellationToken = default)
    {
        await _permissionChecker.CheckAsync(CrmPermissions.Quotes.Search);
        var quotes = await InPalOrmAsync(ct => _crm.GetQuotesAsync(ct), cancellationToken);
        return quotes
            .Where(quote => opportunityId is null || quote.OpportunityId == opportunityId)
            .OrderBy(quote => quote.QuoteNumber, StringComparer.Ordinal)
            .Select(MapToDto)
            .ToList();
    }

    public async Task<CrmQuoteDto?> GetQuoteByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await _permissionChecker.CheckAsync(CrmPermissions.Quotes.Get);
        var quote = await InPalOrmAsync(ct => _crm.GetQuoteAsync(id, ct), cancellationToken);
        return quote is null ? throw new CrestEntityNotFoundException(nameof(CrmQuote), id) : MapToDto(quote);
    }

    public async Task<CrmQuoteDto> SubmitQuoteAsync(Guid id, CancellationToken cancellationToken = default)
        => await TransitionQuoteAsync(id, CrmPermissions.Quotes.Submit,
            quote => quote.Submit(_currentUser.Id), cancellationToken);

    public async Task<CrmQuoteDto> AcceptQuoteAsync(Guid id, CancellationToken cancellationToken = default)
        => await TransitionQuoteAsync(id, CrmPermissions.Quotes.Accept,
            quote => quote.Accept(_currentUser.Id), cancellationToken);

    public async Task<CrmQuoteDto> RejectQuoteAsync(Guid id, CancellationToken cancellationToken = default)
        => await TransitionQuoteAsync(id, CrmPermissions.Quotes.Reject,
            quote => quote.Reject(_currentUser.Id), cancellationToken);

    public async Task<CrmContractDto> CreateContractAsync(
        CreateCrmContractRequest input, CancellationToken cancellationToken = default)
    {
        await _permissionChecker.CheckAsync(CrmPermissions.Contracts.Create);
        var tenantId = _currentTenant.Id
            ?? throw new InvalidOperationException("A tenant context is required to create CRM contracts.");
        var contract = await InPalOrmAsync(
            async ct =>
            {
                var quote = await _crm.GetQuoteAsync(input.QuoteId, ct)
                    ?? throw new CrestEntityNotFoundException(nameof(CrmQuote), input.QuoteId);
                if (quote.Status != CrmQuoteStatus.Accepted)
                    throw new InvalidOperationException(
                        $"Quote '{quote.QuoteNumber}' is '{quote.Status}'; contracts require an Accepted quote.");
                var existing = await _crm.GetContractsAsync(ct);
                if (existing.Any(candidate =>
                        string.Equals(candidate.ContractNumber, input.ContractNumber, StringComparison.Ordinal)))
                    throw new ArgumentException(
                        $"Contract number '{input.ContractNumber}' already exists.", nameof(input));
                var created = new CrmContract(
                    Guid.NewGuid(),
                    tenantId,
                    input.ContractNumber,
                    quote.OpportunityId,
                    quote.Id,
                    quote.Amount,
                    _currentUser.OrganizationId,
                    _currentUser.Id);
                await _crm.InsertContractAsync(created, ct);
                return created;
            },
            cancellationToken);
        return MapToDto(contract);
    }

    public async Task<IReadOnlyList<CrmContractDto>> GetContractsAsync(
        Guid? opportunityId, CancellationToken cancellationToken = default)
    {
        await _permissionChecker.CheckAsync(CrmPermissions.Contracts.Search);
        var contracts = await InPalOrmAsync(ct => _crm.GetContractsAsync(ct), cancellationToken);
        return contracts
            .Where(contract => opportunityId is null || contract.OpportunityId == opportunityId)
            .OrderBy(contract => contract.ContractNumber, StringComparer.Ordinal)
            .Select(MapToDto)
            .ToList();
    }

    public async Task<CrmContractDto?> GetContractByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await _permissionChecker.CheckAsync(CrmPermissions.Contracts.Get);
        var contract = await InPalOrmAsync(ct => _crm.GetContractAsync(id, ct), cancellationToken);
        return contract is null
            ? throw new CrestEntityNotFoundException(nameof(CrmContract), id)
            : MapToDto(contract);
    }

    public async Task<CrmContractDto> ActivateContractAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await _permissionChecker.CheckAsync(CrmPermissions.Contracts.Activate);
        var contract = await InPalOrmAsync(
            async ct =>
            {
                var loaded = await _crm.GetContractAsync(id, ct)
                    ?? throw new CrestEntityNotFoundException(nameof(CrmContract), id);
                var quote = await _crm.GetQuoteAsync(loaded.QuoteId, ct)
                    ?? throw new CrestEntityNotFoundException(nameof(CrmQuote), loaded.QuoteId);
                if (quote.Status != CrmQuoteStatus.Accepted)
                    throw new InvalidOperationException(
                        $"Quote '{quote.QuoteNumber}' is '{quote.Status}'; activation requires an Accepted quote.");
                loaded.Activate(_currentUser.Id);

                var opportunity = await _crm.GetOpportunityAsync(loaded.OpportunityId, ct)
                    ?? throw new CrestEntityNotFoundException(nameof(CrmOpportunity), loaded.OpportunityId);
                if (opportunity.Status == CrmOpportunityStatus.Open)
                {
                    opportunity.MarkWon(_currentUser.Id);
                    await _crm.UpdateOpportunityAsync(opportunity, ct);
                }

                await _crm.UpdateContractAsync(loaded, ct);
                // P2.4：合同生效事件与业务写入在同一 PalORM 帧（原生事务）内原子追加。
                await _outbox.AppendAsync(
                    new CrmContractActivated(
                        loaded.Id,
                        loaded.OpportunityId,
                        loaded.Amount,
                        Guid.TryParse(loaded.TenantId, out var tenantId) ? tenantId : Guid.Empty,
                        new DateTimeOffset(loaded.SignedAt ?? DateTime.UtcNow, TimeSpan.Zero)),
                    ct);
                return loaded;
            },
            cancellationToken);
        return MapToDto(contract);
    }

    public async Task<CrmContractDto> TerminateContractAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await _permissionChecker.CheckAsync(CrmPermissions.Contracts.Terminate);
        var contract = await InPalOrmAsync(
            async ct =>
            {
                var loaded = await _crm.GetContractAsync(id, ct)
                    ?? throw new CrestEntityNotFoundException(nameof(CrmContract), id);
                loaded.Terminate(_currentUser.Id);
                await _crm.UpdateContractAsync(loaded, ct);
                return loaded;
            },
            cancellationToken);
        return MapToDto(contract);
    }

    private async Task<CrmQuoteDto> TransitionQuoteAsync(
        Guid id,
        string permission,
        Action<CrmQuote> transition,
        CancellationToken cancellationToken)
    {
        await _permissionChecker.CheckAsync(permission);
        var quote = await InPalOrmAsync(
            async ct =>
            {
                var loaded = await _crm.GetQuoteAsync(id, ct)
                    ?? throw new CrestEntityNotFoundException(nameof(CrmQuote), id);
                transition(loaded);
                await _crm.UpdateQuoteAsync(loaded, ct);
                return loaded;
            },
            cancellationToken);
        return MapToDto(quote);
    }

    private Task<T> InPalOrmAsync<T>(
        Func<CancellationToken, Task<T>> action, CancellationToken cancellationToken)
        => _unitOfWorkManager.ExecuteAsync(
            action,
            new UnitOfWorkOptions { Provider = OrmProvider.PalORM },
            cancellationToken);

    internal static CrmQuoteDto MapToDto(CrmQuote quote) => new()
    {
        Id = quote.Id,
        TenantId = quote.TenantId,
        QuoteNumber = quote.QuoteNumber,
        OpportunityId = quote.OpportunityId,
        Amount = quote.Amount,
        ValidUntil = quote.ValidUntil,
        Status = quote.Status,
        OrganizationId = quote.OrganizationId,
        CreationTime = quote.CreationTime,
        CreatorId = quote.CreatorId,
        LastModificationTime = quote.LastModificationTime,
        LastModifierId = quote.LastModifierId,
        ConcurrencyStamp = quote.ConcurrencyStamp
    };

    internal static CrmContractDto MapToDto(CrmContract contract) => new()
    {
        Id = contract.Id,
        TenantId = contract.TenantId,
        ContractNumber = contract.ContractNumber,
        OpportunityId = contract.OpportunityId,
        QuoteId = contract.QuoteId,
        Amount = contract.Amount,
        SignedAt = contract.SignedAt,
        Status = contract.Status,
        OrganizationId = contract.OrganizationId,
        CreationTime = contract.CreationTime,
        CreatorId = contract.CreatorId,
        LastModificationTime = contract.LastModificationTime,
        LastModifierId = contract.LastModifierId,
        ConcurrencyStamp = contract.ConcurrencyStamp
    };
}
