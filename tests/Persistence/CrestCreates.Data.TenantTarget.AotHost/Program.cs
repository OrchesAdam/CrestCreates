using System.Data;
using System.Data.Common;
using CrestCreates.Data.TenantTarget;
using CrestCreates.Data.TenantTarget.AotHost;
using Npgsql;

if (args.Length < 2)
{
    Console.Error.WriteLine("usage: <connectionString> <schema> [negative <no-close|second-connection|rebind-bypass>]");
    return 2;
}

var baseConnectionString = args[0];
var runSchema = args[1];
string? negativeControl = null;
if (args.Length >= 3)
{
    if (args[2] != "negative" || args.Length != 4)
    {
        Console.Error.WriteLine("unknown scenario selector");
        return 2;
    }

    negativeControl = args[3];
    if (negativeControl is not ("no-close" or "second-connection" or "rebind-bypass"))
    {
        Console.Error.WriteLine($"unknown negative control '{negativeControl}'");
        return 2;
    }
}

var tenantId = Guid.NewGuid();
var hostConnectionString = new NpgsqlConnectionStringBuilder(baseConnectionString)
{
    SearchPath = runSchema,
}.ConnectionString;
var tenantSchema = "Tenant" + runSchema[^8..] + "M";
var unreservedSchema = "Unreserved" + runSchema[^8..] + "U";
var tenantConnectionString = new NpgsqlConnectionStringBuilder(baseConnectionString)
{
    SearchPath = "\"" + tenantSchema + "\"",
}.ConnectionString;
var unreservedConnectionString = new NpgsqlConnectionStringBuilder(baseConnectionString)
{
    SearchPath = "\"" + unreservedSchema + "\"",
}.ConnectionString;

var dialect = new PgTenantDatabaseDialect();
var factory = new FixtureConnectionFactory(hostConnectionString);
var directory = new FixtureDirectory(factory, dialect, borrowSecondConnection: negativeControl == "second-connection");
var guard = new TenantDatabaseTargetGuard(directory, dialect, factory);
var protocol = new FixtureProtocol(directory, dialect, hostConnectionString, tenantId);

try
{
    await SetupAsync(hostConnectionString, runSchema, tenantSchema, unreservedSchema);
    var reservedKey = await directory.ReserveAsync(tenantId, tenantConnectionString);

    if (negativeControl is not null)
    {
        return await RunNegativeAsync(negativeControl, reservedKey);
    }

    // S1: migration lease on the primitive protocol core, single directory connection.
    Require(await CountLeaseBorrowsAsync() == 1, "the guard must borrow exactly one directory connection");

    Console.WriteLine("CRESTCREATES_TENANT_TARGET_LEASE_OK");

    // S2: protocol protocol driven directly on a raw Npgsql connection.
    await using (var connection = new NpgsqlConnection(tenantConnectionString))
    {
        await OpenVerifiedAsync(protocol, connection);
        Require(connection.State == ConnectionState.Open, "a matching session stays open");
    }

    Console.WriteLine("CRESTCREATES_TENANT_TARGET_INTERCEPTOR_OK");

    // S3: post-open identity mismatch must close the connection; the next open re-verifies.
    var wrongIdentityKey = "0|" + string.Join('|', reservedKey.Split('|')[1..]);
    await directory.SetKeyAsync(tenantId, wrongIdentityKey);
    await using (var connection = new NpgsqlConnection(tenantConnectionString))
    {
        var rejected = false;
        try
        {
            await OpenVerifiedAsync(protocol, connection);
        }
        catch (InvalidOperationException)
        {
            rejected = true;
        }

        Require(rejected, "a wrong session identity must be rejected");
        Require(connection.State == ConnectionState.Closed,
            "verification failure must close the connection, not leave a reusable unverified session");

        await directory.SetKeyAsync(tenantId, reservedKey);
        await OpenVerifiedAsync(protocol, connection);
        Require(connection.State == ConnectionState.Open, "the restored reservation re-verifies on the next open");
    }

    Console.WriteLine("CRESTCREATES_TENANT_TARGET_CLOSE_ON_FAILURE_OK");

    // S4: the lease serializes behind the same advisory lock a rebind would hold.
    await using (var holder = new NpgsqlConnection(hostConnectionString))
    {
        await holder.OpenAsync();
        await using var holderTransaction = await holder.BeginTransactionAsync();
        await using (var lockCommand = holder.CreateCommand())
        {
            lockCommand.CommandText =
                $"SELECT pg_advisory_xact_lock(hashtext('{PgTenantDatabaseDialect.DirectoryLockName}'))";
            await lockCommand.ExecuteNonQueryAsync();
        }

        await using var targetConnection = new NpgsqlConnection(tenantConnectionString);
        var acquiring = guard.AcquireAsync(tenantConnectionString, targetConnection, tenantId).AsTask();
        await Task.Delay(300);
        Require(!acquiring.IsCompleted, "the lease must wait while the directory lock is held");
        await holderTransaction.CommitAsync();
        var lease = await acquiring;
        Require(lease is not null, "the lease is granted once the lock releases");
        await lease!.DisposeAsync();
    }

    Console.WriteLine("CRESTCREATES_TENANT_TARGET_REBIND_MUTEX_OK");

    // S5: quoted mixed-case schema survives canonicalization on both key shapes.
    var structuralKey = dialect.CreateStructuralKey(tenantConnectionString);
    Require(structuralKey.EndsWith("|" + tenantSchema, StringComparison.Ordinal),
        "the structural key preserves the quoted schema case");
    Require(dialect.NormalizeSchema("\"" + tenantSchema + "\"") == tenantSchema,
        "quoted schema normalization preserves case");
    Require(dialect.NormalizeSchema(tenantSchema) == tenantSchema.ToLowerInvariant(),
        "unquoted schema normalization folds case");
    Require(reservedKey.EndsWith("|" + tenantSchema, StringComparison.Ordinal),
        "the managed reservation key preserves the quoted schema case");
    Console.WriteLine("CRESTCREATES_TENANT_TARGET_QUOTED_SCHEMA_OK");

    // S6: changing the configured connection without reserving its schema must fail before opening.
    Require(!await ReboundConnectionOpenedAsync(bypassOpening: false),
        "Opening must refuse the rebound target before reaching the unreserved schema");

    Console.WriteLine("CRESTCREATES_TENANT_TARGET_PREOPEN_BINDING_OK");
    Console.WriteLine("CRESTCREATES_TENANT_TARGET_NATIVE_OK");
    return 0;
}
finally
{
    await DropSchemaAsync(baseConnectionString, tenantSchema);
    await DropSchemaAsync(baseConnectionString, unreservedSchema);
}

async Task<int> RunNegativeAsync(string control, string reservedKey)
{
    switch (control)
    {
        case "no-close":
        {
            // Read the wrong identity without the protocol's close-on-failure step.
            var wrongIdentityKey = "0|" + string.Join('|', reservedKey.Split('|')[1..]);
            await directory.SetKeyAsync(tenantId, wrongIdentityKey);
            await using var connection = new NpgsqlConnection(tenantConnectionString);
            await protocol.OnOpeningAsync(connection);
            await connection.OpenAsync();
            const string mismatchError = "mutant: session mismatch without close";
            var rejected = false;
            try
            {
                var identity = await dialect.ReadSessionIdentityAsync(connection);
                if (!string.Equals(identity, wrongIdentityKey, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException(mismatchError);
                }
            }
            catch (InvalidOperationException exception) when (exception.Message == mismatchError)
            {
                rejected = true;
            }

            Require(rejected, "the mutant must still reject the wrong identity");
            Require(connection.State == ConnectionState.Open, "the mutant must leave the unverified session open");
            break;
        }
        case "second-connection":
            // The fixture directory reads through a second connection while the real guard holds its lock.
            Require(await CountLeaseBorrowsAsync() == 2, "the mutant must borrow exactly one extra directory connection");
            break;
        case "rebind-bypass":
            Require(await ReboundConnectionOpenedAsync(bypassOpening: true),
                "the mutant must reach the unreserved schema before the post-open check rejects it");
            break;
        default:
            throw new InvalidOperationException("The negative control must be validated before running the fixture.");
    }

    Console.WriteLine($"CRESTCREATES_TENANT_TARGET_NEGATIVE_CONTROL_CAUGHT {control}");
    return 1;
}

async Task<int> CountLeaseBorrowsAsync()
{
    var createdBeforeLease = factory.Created;
    await using var targetConnection = new NpgsqlConnection(tenantConnectionString);
    var lease = await guard.AcquireAsync(tenantConnectionString, targetConnection, tenantId);
    Require(lease is not null, "the lease must be granted for a reserved target");
    var borrowed = factory.Created - createdBeforeLease;
    Require(targetConnection.State == ConnectionState.Open, "the lease window keeps the verified session open");
    await lease!.DisposeAsync();
    Require(targetConnection.State == ConnectionState.Closed, "lease disposal closes the connection it opened");
    return borrowed;
}

async Task<bool> ReboundConnectionOpenedAsync(bool bypassOpening)
{
    await using var connection = new NpgsqlConnection(tenantConnectionString);
    if (bypassOpening)
    {
        // Mutate the binding after the original reservation passed Opening. Keep the real Opened check.
        await protocol.OnOpeningAsync(connection);
    }

    await directory.SetConnectionStringWithoutReservingAsync(tenantId, unreservedConnectionString);
    connection.ConnectionString = unreservedConnectionString;
    var opened = false;
    var readsBefore = dialect.SessionReads;
    var expectedError = bypassOpening
        ? "The tenant database connection does not match its reserved target."
        : "The tenant database target no longer matches its reservation.";
    var rejected = false;
    try
    {
        if (!bypassOpening)
        {
            await protocol.OnOpeningAsync(connection);
        }

        await connection.OpenAsync();
        opened = connection.State == ConnectionState.Open;
        await protocol.OnOpenedAsync(connection);
    }
    catch (InvalidOperationException exception) when (exception.Message == expectedError)
    {
        rejected = true;
    }

    Require(rejected, "the rebound target must be rejected at the expected stage");
    Require(connection.State == ConnectionState.Closed, "the rejected connection must be closed");
    Require(dialect.SessionReads - readsBefore == (opened ? 1 : 0),
        "only the connection that reached PostgreSQL may have its session checked");
    return opened;
}

static async Task OpenVerifiedAsync(
    TenantDatabaseConnectionProtocol protocol,
    DbConnection connection)
{
    await protocol.OnOpeningAsync(connection);
    await connection.OpenAsync();
    await protocol.OnOpenedAsync(connection);
}

static void Require(bool condition, string message)
{
    if (!condition)
    {
        throw new InvalidOperationException(message);
    }
}

static async Task SetupAsync(
    string hostConnectionString,
    string runSchema,
    string tenantSchema,
    string unreservedSchema)
{
    await using var connection = new NpgsqlConnection(hostConnectionString);
    await connection.OpenAsync();
    await using var command = connection.CreateCommand();
    command.CommandText = $"""
        CREATE SCHEMA IF NOT EXISTS "{runSchema}";
        CREATE SCHEMA "{tenantSchema}";
        CREATE SCHEMA "{unreservedSchema}";
        CREATE TABLE IF NOT EXISTS tenant_target_directory (
            tenant_id uuid PRIMARY KEY,
            name text NOT NULL,
            connection_string text,
            target_key text,
            is_active boolean NOT NULL);
        """;
    await command.ExecuteNonQueryAsync();
}

static async Task DropSchemaAsync(string connectionString, string schema)
{
    try
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"DROP SCHEMA IF EXISTS \"{schema}\" CASCADE";
        await command.ExecuteNonQueryAsync();
    }
    catch (Exception exception)
    {
        Console.Error.WriteLine($"cleanup failed for schema '{schema}': {exception.Message}");
    }
}