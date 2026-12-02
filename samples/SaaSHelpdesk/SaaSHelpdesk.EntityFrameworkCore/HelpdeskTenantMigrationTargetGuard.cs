using System;
using System.Data;
using System.Data.Common;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Data.EFCore.MultiTenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;

namespace SaaSHelpdesk.EntityFrameworkCore;

public sealed class HelpdeskTenantMigrationTargetGuard(
    ITenantDatabaseStore databaseStore,
    IConfiguration configuration) : ITenantMigrationTargetGuard
{
    public async ValueTask<IAsyncDisposable?> AcquireAsync(
        DbContext targetDbContext,
        Guid tenantId,
        CancellationToken cancellationToken = default)
    {
        var hostConnection = configuration.GetConnectionString("Default")
            ?? throw new InvalidOperationException("The tenant database reservation directory is not configured.");
        var directory = new HelpdeskDbContext(new DbContextOptionsBuilder<HelpdeskDbContext>()
            .UseNpgsql(hostConnection)
            .Options);
        IDbContextTransaction? transaction = null;
        DbConnection? ownedConnection = null;
        try
        {
            transaction = await directory.Database.BeginTransactionAsync(cancellationToken);
            await directory.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock(hashtext({"Helpdesk.TenantDatabaseTargets.V1"}))", cancellationToken);

            var reservation = await databaseStore.GetTargetAsync(tenantId, cancellationToken)
                ?? throw new InvalidOperationException("The tenant database reservation could not be found.");
            if (string.IsNullOrWhiteSpace(reservation.Key))
            {
                throw new InvalidOperationException($"Tenant '{tenantId}' does not have a reserved database target.");
            }

            var configuredConnection = targetDbContext.Database.GetConnectionString();
            if (string.IsNullOrWhiteSpace(configuredConnection) ||
                !string.Equals(
                    DatabaseTargetKey.Create(configuredConnection),
                    DatabaseTargetKey.Create(reservation.ConnectionString ?? string.Empty),
                    StringComparison.Ordinal))
            {
                throw new InvalidOperationException("The tenant migration target no longer matches its configured connection.");
            }

            var connection = targetDbContext.Database.GetDbConnection();
            if (connection.State != ConnectionState.Open)
            {
                ownedConnection = connection;
                await connection.OpenAsync(cancellationToken);
            }

            await using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT system_identifier::text, current_database(), current_schema()
                FROM pg_control_system()
                """;
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken) ||
                reader.IsDBNull(0) || reader.IsDBNull(1) || reader.IsDBNull(2) ||
                !string.Equals(
                    $"{reader.GetString(0)}|{reader.GetString(1)}|{DatabaseTargetKey.NormalizeSchema(reader.GetString(2))}",
                    reservation.Key,
                    StringComparison.Ordinal))
            {
                throw new InvalidOperationException("The tenant migration target no longer matches its reservation.");
            }

            return new ReservationLease(directory, transaction, ownedConnection);
        }
        catch
        {
            await ReleaseAsync(transaction, directory, ownedConnection, acquisitionFailed: true);
            throw;
        }
    }

    private static async ValueTask ReleaseAsync(
        IDbContextTransaction? transaction,
        HelpdeskDbContext directory,
        DbConnection? ownedConnection,
        bool acquisitionFailed)
    {
        Exception? cleanupFailure = null;
        if (acquisitionFailed)
        {
            await CloseTargetAsync();
        }

        await DisposeResourceAsync(transaction);
        await DisposeResourceAsync(directory);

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
        HelpdeskDbContext directory,
        IDbContextTransaction transaction,
        DbConnection? ownedConnection) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() =>
            ReleaseAsync(transaction, directory, ownedConnection, acquisitionFailed: false);
    }
}
