using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;

namespace CrestCreates.Data.TenantTarget;

/// <summary>
/// The authoritative tenant-database directory. <see cref="ReserveAsync"/> is the only mutation
/// entry: implementations must hold the dialect directory lock (shared with migration leases),
/// resolve the managed target, reject conflicts with other tenants, and serialize rebinds.
/// Reservations are sticky: deactivating a tenant never releases or rewrites its target.
/// </summary>
public interface ITenantDatabaseTargetDirectory
{
    Task<TenantDatabaseTarget?> GetTargetAsync(
        Guid tenantId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Reads the reservation on a directory connection that already holds the directory lock
    /// inside an open transaction, so guard and reservation share one directory connection.
    /// </summary>
    Task<TenantDatabaseTarget?> ReadAsync(
        DbConnection directoryConnection,
        Guid tenantId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<TenantDatabaseTarget>> GetTargetsAsync(
        CancellationToken cancellationToken = default);

    Task<string> ReserveAsync(
        Guid tenantId,
        string connectionString,
        CancellationToken cancellationToken = default);
}