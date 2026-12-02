using System;
using System.Data.Common;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace CrestCreates.Data.TenantTarget;

/// <summary>
/// Platform verified-connection lifecycle on relational primitives: the reservation is resolved
/// and structurally bound before a connection opens, and the live session identity is checked
/// once it is open. Any post-open verification failure closes the connection so later operations
/// cannot reuse an unverified session; the next open re-runs the whole protocol.
/// ORM connection interceptors forward their opening/opened events into this core.
/// </summary>
public abstract class TenantDatabaseConnectionProtocol
{
    private readonly ITenantDatabaseTargetDirectory _directory;
    private readonly ITenantDatabaseDialect _dialect;

    // Opening is the only place a connection can be refused before it reaches the target,
    // so the reservation it resolved is handed to Opened for the live-session identity check.
    private readonly ConditionalWeakTable<DbConnection, string> _pendingTargets = new();

    protected TenantDatabaseConnectionProtocol(
        ITenantDatabaseTargetDirectory directory,
        ITenantDatabaseDialect dialect)
    {
        _directory = directory;
        _dialect = dialect;
    }

    /// <summary>
    /// Consumer hook: decides whether this connection belongs to a tenant requiring target
    /// validation (host connections, host tenants, and empty tenant contexts are skipped here).
    /// </summary>
    protected abstract bool TryResolveTenant(string connectionString, out Guid tenantId);

    public async ValueTask OnOpeningAsync(DbConnection connection, CancellationToken cancellationToken = default)
    {
        if (TryResolveTenant(connection.ConnectionString, out var tenantId))
        {
            var target = await _directory.GetTargetAsync(tenantId, cancellationToken);
            _pendingTargets.AddOrUpdate(connection, ValidateReservation(target, connection.ConnectionString));
        }
        else
        {
            _pendingTargets.Remove(connection);
        }
    }

    public void OnOpening(DbConnection connection)
    {
        if (TryResolveTenant(connection.ConnectionString, out var tenantId))
        {
            var target = _directory.GetTargetAsync(tenantId).GetAwaiter().GetResult();
            _pendingTargets.AddOrUpdate(connection, ValidateReservation(target, connection.ConnectionString));
        }
        else
        {
            _pendingTargets.Remove(connection);
        }
    }

    public async Task OnOpenedAsync(DbConnection connection, CancellationToken cancellationToken = default)
    {
        if (_pendingTargets.TryGetValue(connection, out var expectedTarget))
        {
            _pendingTargets.Remove(connection);
            try
            {
                var identity = await _dialect.ReadSessionIdentityAsync(connection, cancellationToken);
                VerifySessionIdentity(identity, expectedTarget);
            }
            catch
            {
                TryClose(connection);
                throw;
            }
        }
    }

    public void OnOpened(DbConnection connection)
    {
        if (_pendingTargets.TryGetValue(connection, out var expectedTarget))
        {
            _pendingTargets.Remove(connection);
            try
            {
                var identity = _dialect.ReadSessionIdentity(connection);
                VerifySessionIdentity(identity, expectedTarget);
            }
            catch
            {
                TryClose(connection);
                throw;
            }
        }
    }

    private string ValidateReservation(TenantDatabaseTarget? target, string connectionString)
    {
        if (target is null)
        {
            throw new InvalidOperationException("The tenant database reservation could not be found.");
        }

        if (string.IsNullOrWhiteSpace(target.ConnectionString))
        {
            throw new InvalidOperationException("The tenant database connection is not configured.");
        }

        if (!string.Equals(
                _dialect.CreateStructuralKey(connectionString),
                _dialect.CreateStructuralKey(target.ConnectionString),
                StringComparison.Ordinal))
        {
            throw new InvalidOperationException("The tenant database connection does not match its configured target.");
        }

        if (string.IsNullOrWhiteSpace(target.Key))
        {
            throw new InvalidOperationException("The tenant database target no longer matches its reservation.");
        }

        // Structural binding is checked before opening so a re-bound connection cannot reach an unreserved schema.
        if (!string.Equals(
                TenantDatabaseTargetKey.DatabaseSchemaOf(_dialect.CreateStructuralKey(connectionString)),
                TenantDatabaseTargetKey.DatabaseSchemaOf(target.Key),
                StringComparison.Ordinal))
        {
            throw new InvalidOperationException("The tenant database target no longer matches its reservation.");
        }

        return target.Key;
    }

    private static void TryClose(DbConnection connection)
    {
        // The verification failure is authoritative; a provider close failure must not replace it.
        try
        {
            connection.Close();
        }
        catch
        {
        }
    }

    private static void VerifySessionIdentity(string identity, string expectedTarget)
    {
        if (!string.Equals(identity, expectedTarget, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("The tenant database connection does not match its reserved target.");
        }
    }
}