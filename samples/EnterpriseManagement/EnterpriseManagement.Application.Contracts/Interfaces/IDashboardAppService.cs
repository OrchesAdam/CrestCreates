using CrestCreates.Domain.Shared.Attributes;
using EnterpriseManagement.Application.Contracts.DTOs;
using EnterpriseManagement.Domain.Shared.Permissions;

namespace EnterpriseManagement.Application.Contracts.Interfaces;

public interface IDashboardAppService
{
    [AppServiceHttpAction(Verb = HttpProjectionVerb.Get, Route = "summary", Kind = HttpProjectionOperationKind.Query,
        Permissions = new[] { ErpPermissions.Dashboard.Get })]
    Task<DashboardSummaryDto> GetSummaryAsync(CancellationToken cancellationToken = default);
}
