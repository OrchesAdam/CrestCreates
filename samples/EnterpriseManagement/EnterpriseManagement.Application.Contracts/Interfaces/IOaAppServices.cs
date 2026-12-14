using CrestCreates.Domain.Shared.Attributes;
using EnterpriseManagement.Application.Contracts.DTOs;
using EnterpriseManagement.Domain.Shared.Permissions;

namespace EnterpriseManagement.Application.Contracts.Interfaces;

/// <summary>OA 公告：草稿编辑、发布/撤回与删除（发布中的公告须先撤回）。</summary>
public interface IOaAnnouncementAppService
{
    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Get,
        Route = "",
        Kind = HttpProjectionOperationKind.Query,
        Permissions = new[] { OaPermissions.Announcements.Search })]
    Task<IReadOnlyList<OaAnnouncementDto>> GetAllAsync(CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Get,
        Route = "{id}",
        Kind = HttpProjectionOperationKind.Query,
        Permissions = new[] { OaPermissions.Announcements.Get })]
    Task<OaAnnouncementDto?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Post,
        Route = "",
        Kind = HttpProjectionOperationKind.Command,
        Body = HttpProjectionBodyPolicy.Required,
        Permissions = new[] { OaPermissions.Announcements.Create })]
    Task<OaAnnouncementDto> CreateAsync(CreateOaAnnouncementRequest input, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Put,
        Route = "{id}",
        Kind = HttpProjectionOperationKind.Command,
        Body = HttpProjectionBodyPolicy.Required,
        Permissions = new[] { OaPermissions.Announcements.Update })]
    Task<OaAnnouncementDto> UpdateAsync(Guid id, UpdateOaAnnouncementRequest input, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Delete,
        Route = "{id}",
        Kind = HttpProjectionOperationKind.Command,
        Permissions = new[] { OaPermissions.Announcements.Delete })]
    Task DeleteAsync(Guid id, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Post,
        Route = "{id}/publish",
        Kind = HttpProjectionOperationKind.Command,
        Permissions = new[] { OaPermissions.Announcements.Publish })]
    Task<OaAnnouncementDto> PublishAsync(Guid id, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Post,
        Route = "{id}/withdraw",
        Kind = HttpProjectionOperationKind.Command,
        Permissions = new[] { OaPermissions.Announcements.Withdraw })]
    Task<OaAnnouncementDto> WithdrawAsync(Guid id, CancellationToken cancellationToken = default);
}

/// <summary>OA 请假：创建草稿并提交通用审批（HumanTask 承载）。</summary>
public interface IOaLeaveRequestAppService
{
    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Get,
        Route = "",
        Kind = HttpProjectionOperationKind.Query,
        Permissions = new[] { OaPermissions.LeaveRequests.Search })]
    Task<IReadOnlyList<OaLeaveRequestDto>> GetAllAsync(CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Get,
        Route = "{id}",
        Kind = HttpProjectionOperationKind.Query,
        Permissions = new[] { OaPermissions.LeaveRequests.Get })]
    Task<OaLeaveRequestDto?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Post,
        Route = "",
        Kind = HttpProjectionOperationKind.Command,
        Body = HttpProjectionBodyPolicy.Required,
        Permissions = new[] { OaPermissions.LeaveRequests.Create })]
    Task<OaLeaveRequestDto> CreateAsync(CreateOaLeaveRequest input, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Post,
        Route = "{id}/submit",
        Kind = HttpProjectionOperationKind.Command,
        Permissions = new[] { OaPermissions.LeaveRequests.Submit })]
    Task<OaLeaveRequestDto> SubmitAsync(Guid id, CancellationToken cancellationToken = default);
}

/// <summary>OA 报销：创建草稿并提交通用审批（HumanTask 承载）。</summary>
public interface IOaExpenseClaimAppService
{
    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Get,
        Route = "",
        Kind = HttpProjectionOperationKind.Query,
        Permissions = new[] { OaPermissions.ExpenseClaims.Search })]
    Task<IReadOnlyList<OaExpenseClaimDto>> GetAllAsync(CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Get,
        Route = "{id}",
        Kind = HttpProjectionOperationKind.Query,
        Permissions = new[] { OaPermissions.ExpenseClaims.Get })]
    Task<OaExpenseClaimDto?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Post,
        Route = "",
        Kind = HttpProjectionOperationKind.Command,
        Body = HttpProjectionBodyPolicy.Required,
        Permissions = new[] { OaPermissions.ExpenseClaims.Create })]
    Task<OaExpenseClaimDto> CreateAsync(CreateOaExpenseClaimRequest input, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Post,
        Route = "{id}/submit",
        Kind = HttpProjectionOperationKind.Command,
        Permissions = new[] { OaPermissions.ExpenseClaims.Submit })]
    Task<OaExpenseClaimDto> SubmitAsync(Guid id, CancellationToken cancellationToken = default);
}
