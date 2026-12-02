using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;

namespace CrestCreates.Data.EFCore.MultiTenancy;

/// <summary>
/// Holds the authoritative tenant-database reservation still valid for the whole migration window.
/// </summary>
public interface ITenantMigrationTargetGuard
{
    ValueTask<IAsyncDisposable?> AcquireAsync(
        DbContext targetDbContext,
        Guid tenantId,
        CancellationToken cancellationToken = default);
}
