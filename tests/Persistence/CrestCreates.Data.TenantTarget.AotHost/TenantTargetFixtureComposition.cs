using System.Data.Common;
using CrestCreates.Data.TenantTarget;
using Npgsql;

namespace CrestCreates.Data.TenantTarget.AotHost;

/// <summary>
/// PostgreSQL dialect for the S1 native gate; mirrors the consumer-side dialect shape that
/// S2 migrates from the sample-local DatabaseTargetKey. Raw Npgsql only, no EF services.
/// </summary>
internal sealed class PgTenantDatabaseDialect : ITenantDatabaseDialect
{
    internal const string DirectoryLockName = "TenantTarget.AotFixture.V1";

    public int SessionReads;

    public string CreateStructuralKey(string connectionString)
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

    public string NormalizeSchema(string schema)
    {
        if (string.IsNullOrWhiteSpace(schema) || schema.Contains('\0'))
        {
            throw new InvalidOperationException("PostgreSQL schema name cannot be empty.");
        }

        return schema.Length >= 2 && schema[0] == '"' && schema[^1] == '"'
            ? schema[1..^1].Replace("\"\"", "\"")
            : schema.ToLowerInvariant();
    }

    public async Task<string> ResolveManagedTargetAsync(
        string connectionString,
        CancellationToken cancellationToken = default)
    {
        var target = new NpgsqlConnectionStringBuilder(connectionString);
        var database = target.Database?.Trim();
        var schema = RequireExplicitSchema(target);
        if (string.IsNullOrWhiteSpace(database))
        {
            throw new InvalidOperationException("Tenant database connections must specify a PostgreSQL database.");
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

    public async Task AcquireDirectoryLockAsync(
        DbConnection directoryConnection,
        CancellationToken cancellationToken = default)
    {
        await using var command = directoryConnection.CreateCommand();
        command.CommandText = $"SELECT pg_advisory_xact_lock(hashtext('{DirectoryLockName}'))";
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<string> ReadSessionIdentityAsync(
        DbConnection connection,
        CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref SessionReads);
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

        return FormatSessionIdentity(reader);
    }

    public string ReadSessionIdentity(DbConnection connection)
    {
        Interlocked.Increment(ref SessionReads);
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

        return FormatSessionIdentity(reader);
    }

    private string FormatSessionIdentity(DbDataReader reader)
    {
        if (reader.IsDBNull(0) || reader.IsDBNull(1) || reader.IsDBNull(2))
        {
            throw new InvalidOperationException("The opened tenant database target could not be verified.");
        }

        // current_schema() is the authoritative live name; re-normalizing it would fold
        // quoted mixed-case schemas a second time and break the reservation match.
        return $"{reader.GetString(0)}|{reader.GetString(1)}|{reader.GetString(2)}";
    }

    private static string RequireExplicitSchema(NpgsqlConnectionStringBuilder builder)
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

        return configuredSchema.Length >= 2 && configuredSchema[0] == '"' && configuredSchema[^1] == '"'
            ? configuredSchema[1..^1].Replace("\"\"", "\"")
            : configuredSchema.ToLowerInvariant();
    }
}

internal sealed class FixtureConnectionFactory(string hostConnectionString) : ITenantDatabaseDirectoryContextFactory
{
    public int Created;

    public DbConnection CreateConnection()
    {
        Created++;
        return new NpgsqlConnection(hostConnectionString);
    }
}

internal sealed class FixtureDirectory(
    FixtureConnectionFactory factory,
    PgTenantDatabaseDialect dialect,
    bool borrowSecondConnection) : ITenantDatabaseTargetDirectory
{
    public async Task<TenantDatabaseTarget?> GetTargetAsync(
        Guid tenantId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = factory.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        return await ReadRowAsync(connection, tenantId, cancellationToken);
    }

    public Task<TenantDatabaseTarget?> ReadAsync(
        DbConnection directoryConnection,
        Guid tenantId,
        CancellationToken cancellationToken = default) =>
        borrowSecondConnection
            ? GetTargetAsync(tenantId, cancellationToken)
            : ReadRowAsync(directoryConnection, tenantId, cancellationToken);

    public async Task<IReadOnlyList<TenantDatabaseTarget>> GetTargetsAsync(
        CancellationToken cancellationToken = default)
    {
        await using var connection = factory.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT tenant_id, name, connection_string, target_key, is_active FROM tenant_target_directory";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var targets = new List<TenantDatabaseTarget>();
        while (await reader.ReadAsync(cancellationToken))
        {
            targets.Add(ReadTarget(reader));
        }

        return targets;
    }

    public async Task<string> ReserveAsync(
        Guid tenantId,
        string connectionString,
        CancellationToken cancellationToken = default)
    {
        await using var connection = factory.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await dialect.AcquireDirectoryLockAsync(connection, cancellationToken);
        var key = await dialect.ResolveManagedTargetAsync(connectionString, cancellationToken);

        await using (var conflictCommand = connection.CreateCommand())
        {
            conflictCommand.CommandText =
                "SELECT tenant_id FROM tenant_target_directory WHERE tenant_id <> @id AND target_key = @key";
            conflictCommand.Parameters.Add(new NpgsqlParameter("id", tenantId));
            conflictCommand.Parameters.Add(new NpgsqlParameter("key", key));
            var conflict = await conflictCommand.ExecuteScalarAsync(cancellationToken);
            if (conflict is Guid conflicting)
            {
                throw new InvalidOperationException(
                    $"Tenant '{tenantId}' shares a database target with tenant '{conflicting}'.");
            }
        }

        await using (var upsert = connection.CreateCommand())
        {
            upsert.CommandText = """
                INSERT INTO tenant_target_directory (tenant_id, name, connection_string, target_key, is_active)
                VALUES (@id, @name, @cs, @key, TRUE)
                ON CONFLICT (tenant_id) DO UPDATE
                SET connection_string = EXCLUDED.connection_string, target_key = EXCLUDED.target_key
                """;
            upsert.Parameters.Add(new NpgsqlParameter("id", tenantId));
            upsert.Parameters.Add(new NpgsqlParameter("name", "tenant"));
            upsert.Parameters.Add(new NpgsqlParameter("cs", connectionString));
            upsert.Parameters.Add(new NpgsqlParameter("key", key));
            await upsert.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return key;
    }

    public async Task SetKeyAsync(Guid tenantId, string key, CancellationToken cancellationToken = default)
    {
        await using var connection = factory.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "UPDATE tenant_target_directory SET target_key = @key WHERE tenant_id = @id";
        command.Parameters.Add(new NpgsqlParameter("key", key));
        command.Parameters.Add(new NpgsqlParameter("id", tenantId));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task SetConnectionStringWithoutReservingAsync(Guid tenantId, string connectionString)
    {
        await using var connection = factory.CreateConnection();
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "UPDATE tenant_target_directory SET connection_string = @cs WHERE tenant_id = @id";
        command.Parameters.Add(new NpgsqlParameter("cs", connectionString));
        command.Parameters.Add(new NpgsqlParameter("id", tenantId));
        if (await command.ExecuteNonQueryAsync() != 1)
        {
            throw new InvalidOperationException("The fixture must rebind exactly one tenant connection string.");
        }
    }

    private static async Task<TenantDatabaseTarget?> ReadRowAsync(
        DbConnection connection,
        Guid tenantId,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT tenant_id, name, connection_string, target_key, is_active FROM tenant_target_directory WHERE tenant_id = @id";
        command.Parameters.Add(new NpgsqlParameter("id", tenantId));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadTarget(reader) : null;
    }

    private static TenantDatabaseTarget ReadTarget(DbDataReader reader) => new(
        reader.GetGuid(0),
        reader.GetString(1),
        reader.IsDBNull(2) ? null : reader.GetString(2),
        reader.IsDBNull(3) ? null : reader.GetString(3),
        reader.GetBoolean(4));
}

internal class FixtureProtocol(
    ITenantDatabaseTargetDirectory directory,
    PgTenantDatabaseDialect dialect,
    string hostConnectionString,
    Guid tenantId) : TenantDatabaseConnectionProtocol(directory, dialect)
{
    protected override bool TryResolveTenant(string connectionString, out Guid resolved)
    {
        resolved = tenantId;
        return !string.Equals(
            dialect.CreateStructuralKey(connectionString),
            dialect.CreateStructuralKey(hostConnectionString),
            StringComparison.Ordinal);
    }
}