using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Domain.Permission;
using CrestCreates.Domain.Shared;
using CrestCreates.MultiTenancy.Abstract;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace SaaSHelpdesk.EntityFrameworkCore;

public interface ITenantDatabaseStore
{
    Task<IReadOnlyList<TenantDatabaseTarget>> GetActiveTargetsAsync(
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<TenantDatabaseTarget>> GetTargetsAsync(
        CancellationToken cancellationToken = default);

    Task<TenantDatabaseTarget?> GetTargetAsync(
        Guid tenantId,
        CancellationToken cancellationToken = default);

    Task<string> ReserveAsync(
        Guid tenantId,
        string connectionString,
        CancellationToken cancellationToken = default);
}

public sealed record TenantDatabaseTarget(
    Guid TenantId,
    string Name,
    string? ConnectionString,
    string? Key,
    bool IsActive);

public sealed class TenantDatabaseIsolationStore : ITenantDatabaseStore
{
    private readonly IConfiguration _configuration;

    public TenantDatabaseIsolationStore(IConfiguration configuration)
    {
        _configuration = configuration;
    }

    private HelpdeskDbContext CreateHostContext() => new(
        new DbContextOptionsBuilder<HelpdeskDbContext>()
            .UseNpgsql(_configuration.GetConnectionString("Default"))
            .Options);

    public async Task<IReadOnlyList<TenantDatabaseTarget>> GetActiveTargetsAsync(
        CancellationToken cancellationToken = default)
    {
        var tenants = await GetTargetsAsync(cancellationToken);
        return tenants
            .Where(tenant => tenant.IsActive)
            .ToArray();
    }

    public async Task<IReadOnlyList<TenantDatabaseTarget>> GetTargetsAsync(
        CancellationToken cancellationToken = default)
    {
        await using var db = CreateHostContext();
        var tenants = await db.Tenants
            .AsNoTracking()
            .Select(tenant => new
            {
                tenant.Id,
                tenant.Name,
                tenant.IsActive,
                ConnectionString = tenant.ConnectionStrings
                    .Where(connection => connection.Name == TenantConnectionString.DefaultName)
                    .Select(connection => connection.Value)
                    .SingleOrDefault(),
                Key = EF.Property<string>(tenant, "DatabaseTargetKey"),
            })
            .ToListAsync(cancellationToken);

        return tenants
            .Select(tenant => new TenantDatabaseTarget(
                tenant.Id,
                tenant.Name,
                tenant.ConnectionString,
                tenant.Key,
                tenant.IsActive))
            .ToArray();
    }

    public async Task<TenantDatabaseTarget?> GetTargetAsync(
        Guid tenantId,
        CancellationToken cancellationToken = default)
    {
        await using var db = CreateHostContext();
        return await db.Tenants
            .AsNoTracking()
            .Where(tenant => tenant.Id == tenantId)
            .Select(tenant => new TenantDatabaseTarget(
                tenant.Id,
                tenant.Name,
                tenant.ConnectionStrings
                    .Where(connection => connection.Name == TenantConnectionString.DefaultName)
                    .Select(connection => connection.Value)
                    .SingleOrDefault(),
                EF.Property<string>(tenant, "DatabaseTargetKey"),
                tenant.IsActive))
            .SingleOrDefaultAsync(cancellationToken);
    }

    public async Task<string> ReserveAsync(
        Guid tenantId,
        string connectionString,
        CancellationToken cancellationToken = default)
    {
        await using var db = CreateHostContext();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtext({"Helpdesk.TenantDatabaseTargets.V1"}))", cancellationToken);
        var target = await DatabaseTargetKey.ResolveManagedAsync(connectionString, cancellationToken);
        var conflict = await db.Tenants
            .IgnoreQueryFilters()
            .Where(tenant => tenant.Id != tenantId &&
                             EF.Property<string>(tenant, "DatabaseTargetKey") == target)
            .Select(tenant => tenant.Id)
            .FirstOrDefaultAsync(cancellationToken);
        if (conflict != Guid.Empty)
        {
            throw new InvalidOperationException(
                $"Tenant '{tenantId}' shares a database target with tenant '{conflict}'; isolated tenant databases are required.");
        }

        var tenant = await db.Tenants.IgnoreQueryFilters()
            .SingleAsync(item => item.Id == tenantId, cancellationToken);
        var property = db.Entry(tenant).Property<string>("DatabaseTargetKey");
        var previous = property.CurrentValue;
        if (!string.IsNullOrWhiteSpace(previous) && !string.Equals(previous, target, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Tenant '{tenantId}' database target no longer matches its reservation.");
        }

        property.CurrentValue = target;
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return target;
    }
}

internal sealed class TenantDatabaseReservationInterceptor(
    IConfiguration configuration,
    ICurrentTenant currentTenant) : DbConnectionInterceptor
{
    // Opening is the only place a connection can be refused before it reaches the target,
    // so the reservation it resolved is handed to Opened for the live-session identity check.
    private readonly ConditionalWeakTable<DbConnection, string> pendingTargets = new();

    public override async ValueTask<InterceptionResult> ConnectionOpeningAsync(
        DbConnection connection,
        ConnectionEventData eventData,
        InterceptionResult result,
        CancellationToken cancellationToken = default)
    {
        if (!ShouldValidate(connection.ConnectionString, out var tenantId))
        {
            return await base.ConnectionOpeningAsync(connection, eventData, result, cancellationToken);
        }

        pendingTargets.AddOrUpdate(
            connection,
            await GetExpectedTargetAsync(tenantId!.Value, connection.ConnectionString, cancellationToken));
        return await base.ConnectionOpeningAsync(connection, eventData, result, cancellationToken);
    }

    public override InterceptionResult ConnectionOpening(
        DbConnection connection,
        ConnectionEventData eventData,
        InterceptionResult result)
    {
        if (!ShouldValidate(connection.ConnectionString, out var tenantId))
        {
            return base.ConnectionOpening(connection, eventData, result);
        }

        pendingTargets.AddOrUpdate(connection, GetExpectedTarget(tenantId!.Value, connection.ConnectionString));
        return base.ConnectionOpening(connection, eventData, result);
    }

    public override async Task ConnectionOpenedAsync(
        DbConnection connection,
        ConnectionEndEventData eventData,
        CancellationToken cancellationToken = default)
    {
        if (pendingTargets.TryGetValue(connection, out var expectedTarget))
        {
            pendingTargets.Remove(connection);
            await ValidateOpenedConnectionAsync(connection, expectedTarget, cancellationToken);
        }

        await base.ConnectionOpenedAsync(connection, eventData, cancellationToken);
    }

    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
    {
        if (pendingTargets.TryGetValue(connection, out var expectedTarget))
        {
            pendingTargets.Remove(connection);
            ValidateOpenedConnection(connection, expectedTarget);
        }

        base.ConnectionOpened(connection, eventData);
    }

    private bool ShouldValidate(string connectionString, out Guid? tenantId)
    {
        tenantId = null;
        if (string.IsNullOrWhiteSpace(currentTenant.Id))
        {
            return false;
        }

        var defaultConnectionString = configuration.GetConnectionString("Default");
        if (!string.IsNullOrWhiteSpace(defaultConnectionString) &&
            string.Equals(
                DatabaseTargetKey.Create(connectionString),
                DatabaseTargetKey.Create(defaultConnectionString),
                StringComparison.Ordinal))
        {
            return false;
        }

        if (!Guid.TryParse(currentTenant.Id, out var parsedTenantId))
        {
            throw new InvalidOperationException("The tenant context has an invalid database identity.");
        }

        tenantId = parsedTenantId;
        return true;
    }

    private async Task<string> GetExpectedTargetAsync(Guid tenantId, string connectionString, CancellationToken cancellationToken)
    {
        await using var directory = CreateHostContext();
        var reservation = await directory.Tenants.AsNoTracking()
            .Where(tenant => tenant.Id == tenantId)
            .Select(tenant => new
            {
                tenant.Name,
                Key = EF.Property<string>(tenant, "DatabaseTargetKey"),
                ConnectionString = tenant.ConnectionStrings
                    .Where(connection => connection.Name == TenantConnectionString.DefaultName)
                    .Select(connection => connection.Value)
                    .SingleOrDefault(),
            })
            .SingleOrDefaultAsync(cancellationToken);
        return ValidateReservation(reservation?.Name, reservation?.Key, reservation?.ConnectionString, connectionString);
    }

    private string GetExpectedTarget(Guid tenantId, string connectionString)
    {
        using var directory = CreateHostContext();
        var reservation = directory.Tenants.AsNoTracking()
            .Where(tenant => tenant.Id == tenantId)
            .Select(tenant => new
            {
                tenant.Name,
                Key = EF.Property<string>(tenant, "DatabaseTargetKey"),
                ConnectionString = tenant.ConnectionStrings
                    .Where(connection => connection.Name == TenantConnectionString.DefaultName)
                    .Select(connection => connection.Value)
                    .SingleOrDefault(),
            })
            .SingleOrDefault();
        return ValidateReservation(reservation?.Name, reservation?.Key, reservation?.ConnectionString, connectionString);
    }

    private string ValidateReservation(
        string? name,
        string? key,
        string? reservedConnectionString,
        string connectionString)
    {
        if (name is null)
        {
            throw new InvalidOperationException("The tenant database reservation could not be found.");
        }

        var hostTenantName = configuration["SeedIdentity:TenantId"] ?? "host";
        if (string.Equals(name, hostTenantName, StringComparison.OrdinalIgnoreCase))
        {
            return key ?? string.Empty;
        }

        if (string.IsNullOrWhiteSpace(reservedConnectionString))
        {
            throw new InvalidOperationException("The tenant database connection is not configured.");
        }

        if (!string.Equals(
                DatabaseTargetKey.Create(connectionString),
                DatabaseTargetKey.Create(reservedConnectionString),
                StringComparison.Ordinal))
        {
            throw new InvalidOperationException("The tenant database connection does not match its configured target.");
        }

        if (string.IsNullOrWhiteSpace(key))
        {
            throw new InvalidOperationException("The tenant database target no longer matches its reservation.");
        }

        // Structural binding is checked before opening so a re-bound connection cannot reach an unreserved schema.
        if (!string.Equals(
                DatabaseTargetKey.DatabaseSchemaOf(DatabaseTargetKey.Create(connectionString)),
                DatabaseTargetKey.DatabaseSchemaOf(key),
                StringComparison.Ordinal))
        {
            throw new InvalidOperationException("The tenant database target no longer matches its reservation.");
        }

        return key;
    }

    private HelpdeskDbContext CreateHostContext() => new(
        new DbContextOptionsBuilder<HelpdeskDbContext>()
            .UseNpgsql(configuration.GetConnectionString("Default"))
            .Options);

    private static async Task ValidateOpenedConnectionAsync(
        DbConnection connection,
        string expectedTarget,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT system_identifier::text, current_database(), current_schema()
            FROM pg_control_system()
            """;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            throw new InvalidOperationException("The opened tenant database target could not be verified.");
        }

        ValidateActualTarget(reader, expectedTarget);
    }

    private static void ValidateOpenedConnection(DbConnection connection, string expectedTarget)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT system_identifier::text, current_database(), current_schema()
            FROM pg_control_system()
            """;
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            throw new InvalidOperationException("The opened tenant database target could not be verified.");
        }

        ValidateActualTarget(reader, expectedTarget);
    }

    private static void ValidateActualTarget(DbDataReader reader, string expectedTarget)
    {
        if (reader.IsDBNull(0) || reader.IsDBNull(1) || reader.IsDBNull(2))
        {
            throw new InvalidOperationException("The opened tenant database target could not be verified.");
        }

        var actualTarget = $"{reader.GetString(0)}|{reader.GetString(1)}|{DatabaseTargetKey.NormalizeSchema(reader.GetString(2))}";
        if (!string.Equals(actualTarget, expectedTarget, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("The tenant database connection does not match its reserved target.");
        }
    }
}

public static class DatabaseTargetKey
{
    public static string Create(string connectionString)
    {
        var builder = new NpgsqlConnectionStringBuilder(connectionString);
        var database = builder.Database?.Trim();
        var schema = RequireExplicitSchema(builder);
        if (string.IsNullOrWhiteSpace(builder.Host) || string.IsNullOrWhiteSpace(database))
        {
            throw new InvalidOperationException(
                "Tenant database connections must specify a PostgreSQL host and database.");
        }

        return $"{builder.Host.Trim().ToLowerInvariant()}|{builder.Port}|{database}|{schema}";
    }

    public static async Task<string> ResolveManagedAsync(
        string connectionString,
        CancellationToken cancellationToken = default)
    {
        var target = new NpgsqlConnectionStringBuilder(connectionString);
        var database = target.Database?.Trim();
        var schema = RequireExplicitSchema(target);
        if (string.IsNullOrWhiteSpace(database))
        {
            throw new InvalidOperationException(
                "Tenant database connections must specify a PostgreSQL database.");
        }

        var maintenance = new NpgsqlConnectionStringBuilder(connectionString)
        {
            Database = "postgres",
            SearchPath = "public",
        };
        await using var connection = new NpgsqlConnection(maintenance.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT system_identifier::text FROM pg_control_system()";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken) || reader.IsDBNull(0))
        {
            throw new InvalidOperationException("The managed PostgreSQL instance identity could not be resolved.");
        }

        return $"{reader.GetString(0)}|{database}|{schema}";
    }

    public static string DatabaseSchemaOf(string key)
    {
        var last = key.LastIndexOf('|');
        var previous = last <= 0 ? -1 : key.LastIndexOf('|', last - 1);
        return previous < 0 ? key : key[(previous + 1)..];
    }

    public static string RequireExplicitSchema(NpgsqlConnectionStringBuilder builder)
    {
        var configuredSchemas = (builder.SearchPath ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(value => value.Trim())
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .ToArray();
        if (configuredSchemas.Length != 1)
        {
            throw new InvalidOperationException(
                "Tenant database connections must explicitly configure exactly one PostgreSQL schema in SearchPath.");
        }

        var configuredSchema = configuredSchemas[0];
        if (configuredSchema.Equals("$user", StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "Tenant database connections cannot use the PostgreSQL $user search-path placeholder.");
        }

        return NormalizeSchema(configuredSchema);
    }

    public static string NormalizeSchema(string schema)
    {
        if (string.IsNullOrWhiteSpace(schema) || schema.Contains('\0'))
        {
            throw new InvalidOperationException("PostgreSQL schema name cannot be empty.");
        }

        return schema.Length >= 2 && schema[0] == '"' && schema[^1] == '"'
            ? schema[1..^1].Replace("\"\"", "\"")
            : schema.ToLowerInvariant();
    }
}
