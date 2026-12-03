using System;
using System.Data;
using System.Data.Common;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;

namespace CrestCreates.Data.TenantTarget;

/// <summary>
/// Platform migration-window lease: one directory connection carries the transaction, the
/// dialect directory lock, and the reservation read; the target session identity is verified
/// before the lease is handed out. Every failure path releases what this guard opened.
/// The protocol core runs on relational primitives only; ORM entries forward into it.
/// </summary>
public sealed class TenantDatabaseTargetGuard
{
    private readonly ITenantDatabaseTargetDirectory _directory;
    private readonly ITenantDatabaseDialect _dialect;
    private readonly ITenantDatabaseDirectoryContextFactory _contextFactory;

    public TenantDatabaseTargetGuard(
        ITenantDatabaseTargetDirectory directory,
        ITenantDatabaseDialect dialect,
        ITenantDatabaseDirectoryContextFactory contextFactory)
    {
        _directory = directory;
        _dialect = dialect;
        _contextFactory = contextFactory;
    }

    public async ValueTask<IAsyncDisposable?> AcquireAsync(
        string? targetConnectionString,
        DbConnection targetConnection,
        Guid tenantId,
        CancellationToken cancellationToken = default)
    {
        var directoryConnection = _contextFactory.CreateConnection();
        DbTransaction? transaction = null;
        DbConnection? ownedConnection = null;
        try
        {
            await directoryConnection.OpenAsync(cancellationToken);
            transaction = await directoryConnection.BeginTransactionAsync(cancellationToken);
            await _dialect.AcquireDirectoryLockAsync(directoryConnection, cancellationToken);

            var reservation = await _directory.ReadAsync(directoryConnection, tenantId, cancellationToken);
            if (reservation is null || string.IsNullOrWhiteSpace(reservation.Key))
            {
                throw new InvalidOperationException(
                    $"Tenant '{tenantId}' has no database target reservation; isolated tenant databases are required.");
            }

            if (string.IsNullOrWhiteSpace(reservation.ConnectionString))
            {
                throw new InvalidOperationException(
                    $"Tenant '{tenantId}' database connection is not configured.");
            }

            if (string.IsNullOrWhiteSpace(targetConnectionString) ||
                !string.Equals(
                    _dialect.CreateStructuralKey(targetConnectionString),
                    _dialect.CreateStructuralKey(reservation.ConnectionString),
                    StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"Tenant '{tenantId}' database connection does not match its configured target.");
            }

            if (targetConnection.State != ConnectionState.Open)
            {
                ownedConnection = targetConnection;
                await targetConnection.OpenAsync(cancellationToken);
            }

            var identity = await _dialect.ReadSessionIdentityAsync(targetConnection, cancellationToken);
            if (!string.Equals(identity, reservation.Key, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"Tenant '{tenantId}' database connection does not match its reserved target.");
            }

            return new ReservationLease(transaction, directoryConnection, ownedConnection);
        }
        catch
        {
            await ReleaseAsync(transaction, directoryConnection, ownedConnection, acquisitionFailed: true);
            throw;
        }
    }

    private static async ValueTask ReleaseAsync(
        DbTransaction? transaction,
        DbConnection directoryConnection,
        DbConnection? ownedConnection,
        bool acquisitionFailed)
    {
        Exception? cleanupFailure = null;
        if (acquisitionFailed)
        {
            await CloseTargetAsync();
        }

        await DisposeResourceAsync(transaction);
        await DisposeResourceAsync(directoryConnection);

        if (!acquisitionFailed)
        {
            await CloseTargetAsync();
            if (cleanupFailure is not null)
            {
                ExceptionDispatchInfo.Throw(cleanupFailure);
            }
        }

        async ValueTask DisposeResourceAsync(IAsyncDisposable? resource)
        {
            if (resource is not null)
            {
                try
                {
                    await resource.DisposeAsync();
                }
                catch (Exception exception)
                {
                    cleanupFailure ??= exception;
                }
            }
        }

        async ValueTask CloseTargetAsync()
        {
            if (ownedConnection is not null)
            {
                try
                {
                    await ownedConnection.CloseAsync();
                }
                catch (Exception exception)
                {
                    cleanupFailure ??= exception;
                }
            }
        }
    }

    private sealed class ReservationLease(
        DbTransaction transaction,
        DbConnection directoryConnection,
        DbConnection? ownedConnection) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() =>
            ReleaseAsync(transaction, directoryConnection, ownedConnection, acquisitionFailed: false);
    }
}