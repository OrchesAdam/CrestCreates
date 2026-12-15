using CrestCreates.Domain.Shared.Attributes;
using EnterpriseManagement.Application.Contracts.DTOs;
using EnterpriseManagement.Domain.Shared.Permissions;

namespace EnterpriseManagement.Application.Contracts.Interfaces;

/// <summary>CRM 商务单据：报价流转与合同生效（合同生效即赢单）。</summary>
public interface ICrmSalesAppService
{
    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Post,
        Route = "quotes",
        Kind = HttpProjectionOperationKind.Command,
        Body = HttpProjectionBodyPolicy.Required,
        Permissions = new[] { CrmPermissions.Quotes.Create })]
    Task<CrmQuoteDto> CreateQuoteAsync(CreateCrmQuoteRequest input, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Get,
        Route = "quotes",
        Kind = HttpProjectionOperationKind.Query,
        Permissions = new[] { CrmPermissions.Quotes.Search })]
    Task<IReadOnlyList<CrmQuoteDto>> GetQuotesAsync(Guid? opportunityId, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Get,
        Route = "quotes/{id}",
        Kind = HttpProjectionOperationKind.Query,
        Permissions = new[] { CrmPermissions.Quotes.Get })]
    Task<CrmQuoteDto?> GetQuoteByIdAsync(Guid id, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Post,
        Route = "quotes/{id}/submit",
        Kind = HttpProjectionOperationKind.Command,
        Permissions = new[] { CrmPermissions.Quotes.Submit })]
    Task<CrmQuoteDto> SubmitQuoteAsync(Guid id, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Post,
        Route = "quotes/{id}/accept",
        Kind = HttpProjectionOperationKind.Command,
        Permissions = new[] { CrmPermissions.Quotes.Accept })]
    Task<CrmQuoteDto> AcceptQuoteAsync(Guid id, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Post,
        Route = "quotes/{id}/reject",
        Kind = HttpProjectionOperationKind.Command,
        Permissions = new[] { CrmPermissions.Quotes.Reject })]
    Task<CrmQuoteDto> RejectQuoteAsync(Guid id, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Post,
        Route = "contracts",
        Kind = HttpProjectionOperationKind.Command,
        Body = HttpProjectionBodyPolicy.Required,
        Permissions = new[] { CrmPermissions.Contracts.Create })]
    Task<CrmContractDto> CreateContractAsync(CreateCrmContractRequest input, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Get,
        Route = "contracts",
        Kind = HttpProjectionOperationKind.Query,
        Permissions = new[] { CrmPermissions.Contracts.Search })]
    Task<IReadOnlyList<CrmContractDto>> GetContractsAsync(Guid? opportunityId, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Get,
        Route = "contracts/{id}",
        Kind = HttpProjectionOperationKind.Query,
        Permissions = new[] { CrmPermissions.Contracts.Get })]
    Task<CrmContractDto?> GetContractByIdAsync(Guid id, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Post,
        Route = "contracts/{id}/activate",
        Kind = HttpProjectionOperationKind.Command,
        Permissions = new[] { CrmPermissions.Contracts.Activate })]
    Task<CrmContractDto> ActivateContractAsync(Guid id, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Post,
        Route = "contracts/{id}/terminate",
        Kind = HttpProjectionOperationKind.Command,
        Permissions = new[] { CrmPermissions.Contracts.Terminate })]
    Task<CrmContractDto> TerminateContractAsync(Guid id, CancellationToken cancellationToken = default);
}
