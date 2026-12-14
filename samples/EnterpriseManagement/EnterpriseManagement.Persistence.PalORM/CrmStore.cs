using CrestCreates.Authorization.Abstractions;
using CrestCreates.Data.PalORM.Repositories;
using CrestCreates.Data.PalORM.UnitOfWork;
using CrestCreates.Domain.DataFilter;
using CrestCreates.MultiTenancy.Abstract;
using EnterpriseManagement.Application.Contracts.Interfaces;
using EnterpriseManagement.Domain.Entities;
using PalORM.PostgreSql;

namespace EnterpriseManagement.Persistence.PalORM;

/// <summary>CRM 聚合的 PalORM 适配：线索/商机/报价/合同共享调用方持有的工作单元帧。</summary>
public sealed class CrmStore : ICrmRepository
{
    private readonly PalOrmRepository<CrmLead, Guid, PostgreSqlProvider> _leads;
    private readonly PalOrmRepository<CrmOpportunity, Guid, PostgreSqlProvider> _opportunities;
    private readonly PalOrmRepository<CrmQuote, Guid, PostgreSqlProvider> _quotes;
    private readonly PalOrmRepository<CrmContract, Guid, PostgreSqlProvider> _contracts;

    public CrmStore(
        PalOrmUnitOfWork<PostgreSqlProvider> unitOfWork,
        ICurrentTenant currentTenant,
        ICurrentUser currentUser,
        DataFilterState dataFilterState)
    {
        _leads = new PalOrmRepository<CrmLead, Guid, PostgreSqlProvider>(
            unitOfWork, currentTenant, currentUser, currentUserProvider: null, dataFilterState);
        _opportunities = new PalOrmRepository<CrmOpportunity, Guid, PostgreSqlProvider>(
            unitOfWork, currentTenant, currentUser, currentUserProvider: null, dataFilterState);
        _quotes = new PalOrmRepository<CrmQuote, Guid, PostgreSqlProvider>(
            unitOfWork, currentTenant, currentUser, currentUserProvider: null, dataFilterState);
        _contracts = new PalOrmRepository<CrmContract, Guid, PostgreSqlProvider>(
            unitOfWork, currentTenant, currentUser, currentUserProvider: null, dataFilterState);
    }

    public Task<List<CrmLead>> GetLeadsAsync(CancellationToken cancellationToken = default)
        => _leads.GetListAsync(cancellationToken);

    public Task<CrmLead?> GetLeadAsync(Guid id, CancellationToken cancellationToken = default)
        => _leads.GetAsync(id, cancellationToken);

    public async Task InsertLeadAsync(CrmLead lead, CancellationToken cancellationToken = default)
        => await _leads.InsertAsync(lead, cancellationToken).ConfigureAwait(false);

    public async Task UpdateLeadAsync(CrmLead lead, CancellationToken cancellationToken = default)
        => await _leads.UpdateAsync(lead, cancellationToken).ConfigureAwait(false);

    public Task<List<CrmOpportunity>> GetOpportunitiesAsync(CancellationToken cancellationToken = default)
        => _opportunities.GetListAsync(cancellationToken);

    public Task<CrmOpportunity?> GetOpportunityAsync(Guid id, CancellationToken cancellationToken = default)
        => _opportunities.GetAsync(id, cancellationToken);

    public async Task InsertOpportunityAsync(CrmOpportunity opportunity, CancellationToken cancellationToken = default)
        => await _opportunities.InsertAsync(opportunity, cancellationToken).ConfigureAwait(false);

    public async Task UpdateOpportunityAsync(CrmOpportunity opportunity, CancellationToken cancellationToken = default)
        => await _opportunities.UpdateAsync(opportunity, cancellationToken).ConfigureAwait(false);

    public Task<List<CrmQuote>> GetQuotesAsync(CancellationToken cancellationToken = default)
        => _quotes.GetListAsync(cancellationToken);

    public Task<CrmQuote?> GetQuoteAsync(Guid id, CancellationToken cancellationToken = default)
        => _quotes.GetAsync(id, cancellationToken);

    public async Task InsertQuoteAsync(CrmQuote quote, CancellationToken cancellationToken = default)
        => await _quotes.InsertAsync(quote, cancellationToken).ConfigureAwait(false);

    public async Task UpdateQuoteAsync(CrmQuote quote, CancellationToken cancellationToken = default)
        => await _quotes.UpdateAsync(quote, cancellationToken).ConfigureAwait(false);

    public Task<List<CrmContract>> GetContractsAsync(CancellationToken cancellationToken = default)
        => _contracts.GetListAsync(cancellationToken);

    public Task<CrmContract?> GetContractAsync(Guid id, CancellationToken cancellationToken = default)
        => _contracts.GetAsync(id, cancellationToken);

    public async Task InsertContractAsync(CrmContract contract, CancellationToken cancellationToken = default)
        => await _contracts.InsertAsync(contract, cancellationToken).ConfigureAwait(false);

    public async Task UpdateContractAsync(CrmContract contract, CancellationToken cancellationToken = default)
        => await _contracts.UpdateAsync(contract, cancellationToken).ConfigureAwait(false);
}
