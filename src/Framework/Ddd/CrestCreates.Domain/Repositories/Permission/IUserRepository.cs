using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Domain.Permission;
using CrestCreates.Domain.Repositories;

namespace CrestCreates.Domain.Repositories.Permission
{
    public interface IUserRepository : ICrestRepositoryBase<User, Guid>
    {
        /// <summary>
        /// Admission-time identity fact lookup. Bypasses tenant data filters so the stored
        /// identity record (active flag, superadmin fact, tenant binding) decides admission
        /// instead of a filtered view.
        /// </summary>
        Task<User?> FindIdentityRecordAsync(Guid id, CancellationToken cancellationToken = default);

        Task<User?> FindByUserNameAsync(string userName, CancellationToken cancellationToken = default);
        Task<User?> FindByUserNameAsync(string userName, string tenantId, CancellationToken cancellationToken = default);
        Task<User?> FindByEmailAsync(string email, CancellationToken cancellationToken = default);
        Task<List<User>> GetByOrganizationIdAsync(Guid organizationId, CancellationToken cancellationToken = default);
        Task<List<User>> GetListByTenantIdAsync(string tenantId, CancellationToken cancellationToken = default);
        Task<int> GetCountByTenantIdAsync(string tenantId, CancellationToken cancellationToken = default);
    }
}
