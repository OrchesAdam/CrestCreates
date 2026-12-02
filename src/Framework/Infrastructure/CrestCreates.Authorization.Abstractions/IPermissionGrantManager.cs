using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Domain.Shared.Permissions;
using CrestCreates.Core.Abstractions.Identity;

namespace CrestCreates.Authorization.Abstractions;

public interface IPermissionGrantManager
{
    Task GrantAsync(PermissionGrantInfo grant, CancellationToken cancellationToken = default);

    Task RevokeAsync(PermissionGrantInfo grant, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PermissionGrantInfo>> GetGrantsAsync(
        SubjectRef subject,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PermissionName>> GetEffectivePermissionsAsync(
        SubjectId subjectId,
        IReadOnlyCollection<RoleId> roleIds,
        TenantId? tenantId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Authentication-provider subjects are evaluated exclusively through their provider role keys;
    /// identity (user and role) grants are not read on this path.
    /// </summary>
    Task<IReadOnlyList<PermissionName>> GetEffectivePermissionsAsync(
        SubjectId subjectId,
        IReadOnlyCollection<ProviderRoleKey> providerRoleKeys,
        TenantId? tenantId,
        CancellationToken cancellationToken = default);
}
