using CrestCreates.Domain.Shared.Attributes;
using EnterpriseManagement.Application.Contracts.DTOs;
using EnterpriseManagement.Domain.Shared.Permissions;

namespace EnterpriseManagement.Application.Contracts.Interfaces;

/// <summary>CRM 销售漏斗：线索资格化/转化与商机输单。</summary>
public interface ICrmPipelineAppService
{
    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Post,
        Route = "leads",
        Kind = HttpProjectionOperationKind.Command,
        Body = HttpProjectionBodyPolicy.Required,
        Permissions = new[] { CrmPermissions.Leads.Create })]
    Task<CrmLeadDto> CreateLeadAsync(CreateCrmLeadRequest input, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Get,
        Route = "leads",
        Kind = HttpProjectionOperationKind.Query,
        Permissions = new[] { CrmPermissions.Leads.Search })]
    Task<IReadOnlyList<CrmLeadDto>> GetLeadsAsync(CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Get,
        Route = "leads/{id}",
        Kind = HttpProjectionOperationKind.Query,
        Permissions = new[] { CrmPermissions.Leads.Get })]
    Task<CrmLeadDto?> GetLeadByIdAsync(Guid id, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Post,
        Route = "leads/{id}/qualify",
        Kind = HttpProjectionOperationKind.Command,
        Permissions = new[] { CrmPermissions.Leads.Qualify })]
    Task<CrmLeadDto> QualifyAsync(Guid id, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Post,
        Route = "leads/{id}/disqualify",
        Kind = HttpProjectionOperationKind.Command,
        Permissions = new[] { CrmPermissions.Leads.Disqualify })]
    Task<CrmLeadDto> DisqualifyAsync(Guid id, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Post,
        Route = "leads/{id}/convert",
        Kind = HttpProjectionOperationKind.Command,
        Body = HttpProjectionBodyPolicy.Required,
        Permissions = new[] { CrmPermissions.Leads.Convert })]
    Task<CrmOpportunityDto> ConvertAsync(Guid id, ConvertCrmLeadRequest input, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Get,
        Route = "opportunities",
        Kind = HttpProjectionOperationKind.Query,
        Permissions = new[] { CrmPermissions.Opportunities.Search })]
    Task<IReadOnlyList<CrmOpportunityDto>> GetOpportunitiesAsync(Guid? customerId, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Get,
        Route = "opportunities/{id}",
        Kind = HttpProjectionOperationKind.Query,
        Permissions = new[] { CrmPermissions.Opportunities.Get })]
    Task<CrmOpportunityDto?> GetOpportunityByIdAsync(Guid id, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Post,
        Route = "opportunities/{id}/lose",
        Kind = HttpProjectionOperationKind.Command,
        Permissions = new[] { CrmPermissions.Opportunities.Lose })]
    Task<CrmOpportunityDto> LoseOpportunityAsync(Guid id, CancellationToken cancellationToken = default);
}
