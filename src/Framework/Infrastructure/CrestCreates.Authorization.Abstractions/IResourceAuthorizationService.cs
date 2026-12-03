using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace CrestCreates.Authorization.Abstractions;

/// <summary>
/// The single entry point for instance-level (L2) authorization. Handlers that loaded a resource
/// call this after the action-level admission; no other component may evaluate resource ACLs,
/// ownership or policies. A missing or anonymous frame denies, an unregistered resource type
/// denies, and a resource tenant that differs from the frame tenant denies.
/// </summary>
public interface IResourceAuthorizationService
{
    Task<ResourceAuthorizationResult> AuthorizeAsync(
        ResourceAuthorizationRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Decides a list page in one pass. Results align with <see cref="ResourceAuthorizationBatchRequest.Resources"/>
    /// by index and are identical to the per-resource decisions.
    /// </summary>
    Task<IReadOnlyList<ResourceAuthorizationResult>> AuthorizeManyAsync(
        ResourceAuthorizationBatchRequest request,
        CancellationToken cancellationToken = default);
}
