using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Domain.Shared.Permissions;

namespace CrestCreates.Authorization.Abstractions;

/// <summary>
/// Authorization-cleanup ports. Identity and tenant deletion must go through these ports so a
/// later recreation of the same name or key never inherits stale grants. Purging is idempotent:
/// zero matching rows is success.
/// </summary>
public interface IPermissionGrantPurgeService
{
    /// <summary>Removes every grant whose subject is the given user, role or provider role.</summary>
    Task<int> PurgeSubjectAsync(SubjectRef subject, CancellationToken cancellationToken = default);

    /// <summary>Removes every grant of the given role identity.</summary>
    Task<int> PurgeRoleAsync(RoleId roleId, CancellationToken cancellationToken = default);

    /// <summary>Removes every tenant-scoped grant of the given tenant.</summary>
    Task<int> PurgeTenantAsync(TenantId tenantId, CancellationToken cancellationToken = default);
}
