using CrestCreates.Core.Abstractions.Identity;
using CrestCreates.Domain.Shared.Attributes;
using Npgsql;
using PalORM;
using PalORM.PostgreSql;

if (args is [])
{
    var workflowId = new WorkflowId("p0.crest.net10");
    if (workflowId.RequireValue() != "p0.crest.net10" || P0State.Ready.GetDisplayName() != "P0 generated")
        throw new InvalidOperationException("Crest net10.0 contract or generated enum failed.");
    Console.WriteLine("P0_CREST_NET10_CONTRACT_AND_GENERATOR_OK");
    await PalORM.AotTest.Pg.Program.RunAsync();
    Console.WriteLine("P0_PACKAGE_POSTGRESQL_OK");
    return 0;
}

if (args is not ["external-connection"] and not ["same-session-rollback"] and not ["expired-transaction"])
    return 2;

var connectionString = Environment.GetEnvironmentVariable("PALORM_PG_CONNECTION")
    ?? throw new InvalidOperationException("PALORM_PG_CONNECTION is required.");
await using var external = new NpgsqlConnection(connectionString);
await external.OpenAsync();
await using var session = await DataSession<PostgreSqlProvider>.CreateAsync(new DbOptions
{
    ConnectionString = connectionString
});

if (args is ["external-connection"])
{
    await using var externalTransaction = await external.BeginTransactionAsync();
    try
    {
        session.UseTransaction(externalTransaction);
    }
    catch (ArgumentException ex) when (ex.Message.Contains("primary connection", StringComparison.Ordinal))
    {
        Console.Error.WriteLine("P0_RED_EXTERNAL_CONNECTION: UseTransaction rejected a live transaction from the caller-owned connection.");
        return 10;
    }

    return 11;
}

var id = Guid.NewGuid();
await using (var create = new NpgsqlCommand(
    "CREATE TABLE IF NOT EXISTS p0_managed_probe (id uuid PRIMARY KEY)", external))
{
    await create.ExecuteNonQueryAsync();
}

await using var transaction = await session.GetRawConnection().BeginTransactionAsync();
session.UseTransaction(transaction);
if (await session.ExecuteAsync($"INSERT INTO p0_managed_probe(id) VALUES ({id})") != 1)
    throw new InvalidOperationException("Expected one transaction-local insert.");
if (await session.ScalarAsync<long>($"SELECT count(*) FROM p0_managed_probe WHERE id = {id}") != 1)
    throw new InvalidOperationException("Expected one visible row in the source transaction.");

await transaction.RollbackAsync();
await transaction.DisposeAsync();

if (args is ["expired-transaction"])
{
    for (int attempt = 0; attempt < 2; attempt++)
    {
        try
        {
            await session.ExecuteAsync($"INSERT INTO p0_managed_probe(id) VALUES ({id})");
            throw new InvalidOperationException("An expired transaction accepted a write.");
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("disposed externally", StringComparison.Ordinal))
        {
        }
    }
}

await using var observe = new NpgsqlCommand("SELECT count(*) FROM p0_managed_probe WHERE id = @id", external);
observe.Parameters.AddWithValue("id", id);
if (await observe.ExecuteScalarAsync() is not 0L)
    throw new InvalidOperationException("Independent observer saw a row after rollback.");
Console.WriteLine(args[0] == "expired-transaction" ? "P0_EXPIRED_TRANSACTION_OK" : "P0_SAME_SESSION_ROLLBACK_OK");
return 0;

public enum P0State
{
    [EnumDisplay("P0 generated")]
    Ready
}
