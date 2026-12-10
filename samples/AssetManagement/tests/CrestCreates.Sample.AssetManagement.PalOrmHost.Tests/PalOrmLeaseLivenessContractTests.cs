using CrestCreates.Data.Abstractions;
using CrestCreates.Data.PalORM.UnitOfWork;
using CrestCreates.Sample.AssetManagement.Host;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using PalORM.PostgreSql;
using Xunit;

namespace CrestCreates.Sample.AssetManagement.PalOrmHost.Tests;

/// <summary>
/// G5-R1-04 验收：lease 活性复用 PalORM 受管会话事实（事务对象终结/连接不可操作即失效），
/// 借用边界拒绝死事务与外部资源签发的 lease；不引入第二套 lease 状态机。
/// </summary>
[Collection("palorm-host")]
public sealed class PalOrmLeaseLivenessContractTests
{
    private const string TenantA = "tenant-a";

    [Fact]
    public async Task Lease_becomes_invalid_after_native_transaction_loss()
    {
        await using var factory = new AssetPalOrmHostFactory();
        try
        {
            using var scope = factory.Services.CreateScope();
            SetIdentity(scope);
            var manager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
            var leaseProvider = (IUnitOfWorkTransactionLeaseProvider)scope.ServiceProvider
                .GetRequiredService<PalOrmUnitOfWork<PostgreSqlProvider>>();

            await using var work = manager.BeginScope();
            await work.StartAsync();
            leaseProvider.TryAcquireCurrentLease(out var lease).Should().BeTrue();
            lease!.IsValid.Should().BeTrue();

            await LoseNativeTransactionAsync(factory, (PalOrmUnitOfWork<PostgreSqlProvider>)work.UnitOfWork);

            lease.IsValid.Should().BeFalse(
                "an unusable native transaction must lapse the lease even before the owner reaches a terminal state");

            // G5-R2-N01：签发本身也必须拒绝死事务，而不是交出一个无效 lease。
            leaseProvider.TryAcquireCurrentLease(out var deadLease).Should().BeFalse(
                "a dead native transaction must not produce a freshly issued lease");
            deadLease.Should().BeNull();

            var act = () => work.CompleteAsync();
            await act.Should().ThrowAsync<Exception>(
                "the settlement can never confirm a commit on the dead native transaction");
        }
        finally
        {
            await factory.DisposeAsync();
            await factory.DropSchemasAsync();
        }
    }

    [Fact]
    public async Task Borrower_rejects_dead_native_transaction_before_settlement()
    {
        await using var factory = new AssetPalOrmHostFactory();
        try
        {
            using var scope = factory.Services.CreateScope();
            SetIdentity(scope);
            var manager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
            var leaseProvider = (IUnitOfWorkTransactionLeaseProvider)scope.ServiceProvider
                .GetRequiredService<PalOrmUnitOfWork<PostgreSqlProvider>>();
            var borrower = scope.ServiceProvider.GetRequiredService<IPalOrmTransactionBorrower>();

            await using var work = manager.BeginScope();
            await work.StartAsync();
            leaseProvider.TryAcquireCurrentLease(out var lease).Should().BeTrue();
            borrower.TryBorrow(lease!, out var liveTransaction).Should().BeTrue();
            liveTransaction.Should().NotBeNull();

            await LoseNativeTransactionAsync(factory, (PalOrmUnitOfWork<PostgreSqlProvider>)work.UnitOfWork);

            borrower.TryBorrow(lease!, out var deadTransaction).Should().BeFalse(
                "the borrower must refuse a dead native transaction before settlement");
            deadTransaction.Should().BeNull();

            var act = () => work.CompleteAsync();
            await act.Should().ThrowAsync<Exception>();
        }
        finally
        {
            await factory.DisposeAsync();
            await factory.DropSchemasAsync();
        }
    }

    [Fact]
    public async Task Borrower_rejects_lease_from_another_resource()
    {
        await using var factory = new AssetPalOrmHostFactory();
        try
        {
            using var ownerScope = factory.Services.CreateScope();
            SetIdentity(ownerScope);
            var ownerManager = ownerScope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
            var ownerLeaseProvider = (IUnitOfWorkTransactionLeaseProvider)ownerScope.ServiceProvider
                .GetRequiredService<PalOrmUnitOfWork<PostgreSqlProvider>>();

            await using var ownerWork = ownerManager.BeginScope();
            await ownerWork.StartAsync();
            ownerLeaseProvider.TryAcquireCurrentLease(out var foreignLease).Should().BeTrue();
            foreignLease!.IsValid.Should().BeTrue();

            using var otherScope = factory.Services.CreateScope();
            SetIdentity(otherScope);
            var otherBorrower = otherScope.ServiceProvider.GetRequiredService<IPalOrmTransactionBorrower>();

            otherBorrower.TryBorrow(foreignLease, out var stolenTransaction).Should().BeFalse(
                "a lease issued by another unit resource must never borrow a transaction");
            stolenTransaction.Should().BeNull();

            await ownerWork.CompleteAsync();
        }
        finally
        {
            await factory.DisposeAsync();
            await factory.DropSchemasAsync();
        }
    }

    private static async Task LoseNativeTransactionAsync(
        AssetPalOrmHostFactory factory, PalOrmUnitOfWork<PostgreSqlProvider> unit)
    {
        var backendPid = await unit.ScalarAsync<int>($"SELECT pg_backend_pid()");
        await using (var connection = new NpgsqlConnection(
            new NpgsqlConnectionStringBuilder(factory.ServerConnectionString) { Pooling = false }.ConnectionString))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT pg_terminate_backend(@pid)";
            command.Parameters.AddWithValue("pid", backendPid);
            await command.ExecuteScalarAsync();
        }

        // Force the client driver to observe the loss on the managed transaction itself; after
        // this failed round trip the transaction is unusable for any further composition.
        try
        {
            await unit.ScalarAsync<int>($"SELECT 1");
        }
        catch (Exception)
        {
            // Expected: the terminated backend fails the round trip.
        }
    }

    private static void SetIdentity(IServiceScope scope)
        => scope.ServiceProvider.GetRequiredService<AssetExecutionIdentity>().Set(TenantA, "p5-lease");
}
