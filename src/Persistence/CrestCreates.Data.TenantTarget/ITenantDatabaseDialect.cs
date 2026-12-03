using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;

namespace CrestCreates.Data.TenantTarget;

/// <summary>
/// Provider-specific rules for tenant-database targets. The platform owns the directory
/// protocol and connection lifecycle; the dialect supplies key canonicalization, the shared
/// directory lock, and live-session identity reads.
/// </summary>
public interface ITenantDatabaseDialect
{
    string CreateStructuralKey(string connectionString);

    string NormalizeSchema(string schema);

    Task<string> ResolveManagedTargetAsync(
        string connectionString,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Acquires the directory-wide lock on a connection that already carries an open
    /// transaction; the lock is released when that transaction ends.
    /// </summary>
    Task AcquireDirectoryLockAsync(
        DbConnection directoryConnection,
        CancellationToken cancellationToken = default);

    Task<string> ReadSessionIdentityAsync(
        DbConnection connection,
        CancellationToken cancellationToken = default);

    string ReadSessionIdentity(DbConnection connection);
}