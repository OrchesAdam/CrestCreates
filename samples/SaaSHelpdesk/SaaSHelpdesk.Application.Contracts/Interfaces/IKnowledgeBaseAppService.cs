using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Domain.Shared.Attributes;
using SaaSHelpdesk.Application.Contracts.DTOs;
using SaaSHelpdesk.Domain.Shared.Permissions;

namespace SaaSHelpdesk.Application.Contracts.Interfaces;

public interface IKnowledgeBaseAppService
{
    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Post,
        Route = "",
        Kind = HttpProjectionOperationKind.Command,
        Body = HttpProjectionBodyPolicy.Required,
        Permissions = new[] { HelpdeskPermissions.KnowledgeBase.Create },
        RequiresValidator = true,
        Context = HttpProjectionContextRequirement.Tenant)]
    Task<KnowledgeBaseArticleDto> CreateAsync(CreateKnowledgeBaseArticleDto input, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Get,
        Route = "{id}",
        Kind = HttpProjectionOperationKind.Query,
        Permissions = new[] { HelpdeskPermissions.KnowledgeBase.Get },
        Context = HttpProjectionContextRequirement.Tenant)]
    Task<KnowledgeBaseArticleDto?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Get,
        Route = "all",
        Kind = HttpProjectionOperationKind.Query,
        Permissions = new[] { HelpdeskPermissions.KnowledgeBase.Search },
        Context = HttpProjectionContextRequirement.Tenant)]
    Task<IReadOnlyList<KnowledgeBaseArticleDto>> GetAllAsync(CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Put,
        Route = "{id}",
        Kind = HttpProjectionOperationKind.Command,
        Body = HttpProjectionBodyPolicy.Required,
        Permissions = new[] { HelpdeskPermissions.KnowledgeBase.Update },
        Context = HttpProjectionContextRequirement.Tenant)]
    Task<KnowledgeBaseArticleDto> UpdateAsync(Guid id, UpdateKnowledgeBaseArticleDto input, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Delete,
        Route = "{id}",
        Kind = HttpProjectionOperationKind.Command,
        Permissions = new[] { HelpdeskPermissions.KnowledgeBase.Delete },
        RequiresConcurrencyToken = true,
        Context = HttpProjectionContextRequirement.Tenant)]
    Task DeleteAsync(Guid id, string? expectedStamp = null, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Get,
        Route = "publish",
        Kind = HttpProjectionOperationKind.Command,
        Permissions = new[] { HelpdeskPermissions.KnowledgeBase.Publish },
        Context = HttpProjectionContextRequirement.Tenant)]
    Task<KnowledgeBaseArticleDto> PublishAsync(Guid id, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Get,
        Route = "unpublish",
        Kind = HttpProjectionOperationKind.Command,
        Permissions = new[] { HelpdeskPermissions.KnowledgeBase.Publish },
        Context = HttpProjectionContextRequirement.Tenant)]
    Task<KnowledgeBaseArticleDto> UnpublishAsync(Guid id, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Get,
        Route = "increment-view-count",
        Kind = HttpProjectionOperationKind.Command,
        Permissions = new[] { HelpdeskPermissions.KnowledgeBase.Search },
        Context = HttpProjectionContextRequirement.Tenant)]
    Task<KnowledgeBaseArticleDto> IncrementViewCountAsync(Guid id, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Post,
        Route = "search",
        Kind = HttpProjectionOperationKind.Query,
        Permissions = new[] { HelpdeskPermissions.KnowledgeBase.Search },
        Context = HttpProjectionContextRequirement.Tenant)]
    Task<List<KnowledgeBaseArticleDto>> SearchAsync(string keyword, CancellationToken cancellationToken = default);

    [AppServiceHttpAction(
        Verb = HttpProjectionVerb.Get,
        Route = "popular",
        Kind = HttpProjectionOperationKind.Query,
        Permissions = new[] { HelpdeskPermissions.KnowledgeBase.Search },
        Context = HttpProjectionContextRequirement.Tenant)]
    Task<List<KnowledgeBaseArticleDto>> GetPopularAsync(int? count = 10, CancellationToken cancellationToken = default);
}
