using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Domain.Shared.Permissions;

namespace CrestCreates.Authorization.Abstractions;

/// <summary>
/// Supplies the owner of a resource instance for <see cref="ResourceDataScopeMode.Owner"/>.
/// Implementations are registered per resource type and resolved from DI; returning <c>null</c>
/// (resource missing or unowned) denies. Provider failures are not converted into allows.
/// </summary>
public interface IResourceOwnerProvider
{
    Task<SubjectId?> FindOwnerAsync(ResourceRef resource, CancellationToken cancellationToken = default);
}
