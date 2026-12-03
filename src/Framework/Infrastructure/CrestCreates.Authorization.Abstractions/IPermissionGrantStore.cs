using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Domain.Shared.Permissions;
using CrestCreates.Core.Abstractions.Identity;

namespace CrestCreates.Authorization.Abstractions;

public interface IPermissionGrantStore
{
    Task<IReadOnlyList<PermissionGrantInfo>> GetGrantsAsync(
        SubjectRef subject,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PermissionName>> GetGrantedPermissionsAsync(
        SubjectRef subject,
        TenantId? tenantId,
        CancellationToken cancellationToken = default);
}
