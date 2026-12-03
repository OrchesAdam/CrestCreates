using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Core.Abstractions.Identity;
using CrestCreates.Domain.Permission;
using CrestCreates.Domain.Repositories;
using CrestCreates.Domain.Shared.Permissions;

namespace CrestCreates.Domain.Repositories.Permission
{
    public interface IPermissionGrantRepository : ICrestRepositoryBase<PermissionGrant, Guid>
    {
        Task<List<PermissionGrant>> GetListBySubjectAsync(
            SubjectRef subject,
            CancellationToken cancellationToken = default);

        Task<PermissionGrant?> FindAsync(
            PermissionName permissionName,
            SubjectRef subject,
            PermissionGrantScope scope,
            TenantId? tenantId,
            CancellationToken cancellationToken = default);

        Task<List<PermissionGrant>> GetListByTenantIdAsync(
            TenantId tenantId,
            CancellationToken cancellationToken = default);
    }
}
