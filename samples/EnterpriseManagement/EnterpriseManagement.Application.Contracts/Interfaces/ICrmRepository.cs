using EnterpriseManagement.Domain.Entities;

namespace EnterpriseManagement.Application.Contracts.Interfaces;

/// <summary>
/// CRM 有界仓储契约（PalORM）：线索/商机/报价/合同。
/// 调用方负责活动 PalORM 工作单元帧；列表按聚合过滤，不暴露 IQueryable。
/// </summary>
public interface ICrmRepository
{
    Task<List<CrmLead>> GetLeadsAsync(CancellationToken cancellationToken = default);
    Task<CrmLead?> GetLeadAsync(Guid id, CancellationToken cancellationToken = default);
    Task InsertLeadAsync(CrmLead lead, CancellationToken cancellationToken = default);
    Task UpdateLeadAsync(CrmLead lead, CancellationToken cancellationToken = default);

    Task<List<CrmOpportunity>> GetOpportunitiesAsync(CancellationToken cancellationToken = default);
    Task<CrmOpportunity?> GetOpportunityAsync(Guid id, CancellationToken cancellationToken = default);
    Task InsertOpportunityAsync(CrmOpportunity opportunity, CancellationToken cancellationToken = default);
    Task UpdateOpportunityAsync(CrmOpportunity opportunity, CancellationToken cancellationToken = default);

    Task<List<CrmQuote>> GetQuotesAsync(CancellationToken cancellationToken = default);
    Task<CrmQuote?> GetQuoteAsync(Guid id, CancellationToken cancellationToken = default);
    Task InsertQuoteAsync(CrmQuote quote, CancellationToken cancellationToken = default);
    Task UpdateQuoteAsync(CrmQuote quote, CancellationToken cancellationToken = default);

    Task<List<CrmContract>> GetContractsAsync(CancellationToken cancellationToken = default);
    Task<CrmContract?> GetContractAsync(Guid id, CancellationToken cancellationToken = default);
    Task InsertContractAsync(CrmContract contract, CancellationToken cancellationToken = default);
    Task UpdateContractAsync(CrmContract contract, CancellationToken cancellationToken = default);
}
