using CrestCreates.Runtime.Persistence.PostgreSql;
using Npgsql;

namespace CrestCreates.Sample.AssetManagement.E2E.Tests;

internal sealed class AssetProposalReplayPostgreSqlFixture : IAsyncLifetime
{
    private readonly string _schema = $"itest_{Guid.NewGuid():N}";

    public AssetProposalReplayPostgreSqlFixture()
    {
        ConnectionString = Environment.GetEnvironmentVariable("ASSET_MANAGEMENT_RUNTIME_CONNECTION_STRING")
            ?? throw new InvalidOperationException(
                "ASSET_MANAGEMENT_RUNTIME_CONNECTION_STRING must point at the durable PostgreSQL test service.");
    }

    public string ConnectionString { get; private set; } = string.Empty;

    public PostgreSqlRuntimePersistenceOptions Options { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        Options = new PostgreSqlRuntimePersistenceOptions
        {
            ConnectionString = ConnectionString,
            Schema = _schema
        };
        CrestCreates.TestServices.PostgreSqlTestSchemaCleanup.Register(ConnectionString, _schema);
        try
        {
            await new PostgreSqlRuntimeMigrationRunner(Options).ApplyAsync(
                new PostgreSqlRuntimeMigrationOptions { ApplyMigrations = true });
        }
        catch
        {
            // P6 Q5: xUnit skips DisposeAsync when InitializeAsync throws; reclaim the schema here.
            CrestCreates.TestServices.PostgreSqlTestSchemaCleanup.TryDrop(ConnectionString, _schema);
            throw;
        }
    }

    public Task DisposeAsync()
    {
        // P6 Q5: registry drop is idempotent and also unregisters the schema.
        CrestCreates.TestServices.PostgreSqlTestSchemaCleanup.TryDrop(ConnectionString, _schema);
        return Task.CompletedTask;
    }
}
