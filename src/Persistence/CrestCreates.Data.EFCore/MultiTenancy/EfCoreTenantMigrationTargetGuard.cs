using System;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Data.TenantTarget;
using Microsoft.EntityFrameworkCore;

namespace CrestCreates.Data.EFCore.MultiTenancy;

/// <summary>
/// EF Core adapter for the platform migration-window lease. The protocol core runs on relational
/// primitives; this entry only extracts the connection facts from the DbContext and forwards.
/// </summary>
public sealed class EfCoreTenantMigrationTargetGuard : ITenantMigrationTargetGuard
{
    private readonly TenantDatabaseTargetGuard _guard;

    public EfCoreTenantMigrationTargetGuard(TenantDatabaseTargetGuard guard)
    {
        _guard = guard;
    }

    public ValueTask<IAsyncDisposable?> AcquireAsync(
        DbContext targetDbContext,
        Guid tenantId,
        CancellationToken cancellationToken = default) =>
        _guard.AcquireAsync(
            targetDbContext.Database.GetConnectionString(),
            targetDbContext.Database.GetDbConnection(),
            tenantId,
            cancellationToken);
}