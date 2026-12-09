using System;
using System.Threading.Tasks;
using CrestCreates.Data.Abstractions;
using CrestCreates.Data.PalORM.UnitOfWork;
using CrestCreates.Domain.DomainEvents;
using CrestCreates.Domain.UnitOfWork;
using FluentAssertions;
using Npgsql;
using PalORM;
using PalORM.PostgreSql;
using Xunit;

namespace CrestCreates.IntegrationTests.PalOrm;

/// <summary>
/// G4A-R6-01 (PalORM side): the Commit Unknown outcome composed with entity concurrency stamps on
/// real PostgreSQL. The old-stamp world is produced by killing the backend inside the managed
/// session (the commit can never be confirmed); the new-stamp world commits the native transaction
/// first and then lets the unit-of-work settlement fail, exactly like a lost COMMIT acknowledgement.
/// Together the cases prove that the in-memory stamp is not authoritative commit evidence, that an
/// unknown outcome never produces a committed notification, and that recovery reads a fresh
/// persistence snapshot in a new scope with no automatic replay of the original write. The stale
/// entity is intentionally not required to fail every retry: in the new-stamp world its stamp equals
/// the actually committed stamp.
/// </summary>
public sealed class PalOrmCommitUnknownStampContractTests : PalOrmRepositoryTestBase
{
    private static readonly Guid CurrentUser = Guid.NewGuid();

    [Fact]
    public async Task Unknown_outcome_keeps_the_old_stamp_and_requires_a_fresh_read()
    {
        var id = Guid.NewGuid();
        var run = await RunUnknownAsync(id, UnknownWorld.RetainsOldState);

        var row = ReadDoc(id)!;
        row.Name.Should().Be("before", "the unresolved transaction must leave the persisted row untouched");
        row.ConcurrencyStamp.Should().Be("stamp-0", "the server still holds the old stamp");

        run.Entity.ConcurrencyStamp.Should().NotBe(
            "stamp-0",
            "the rotated in-memory stamp is not authoritative evidence that the commit happened");
        run.Outcome.Should().Be(UnitOfWorkTransactionOutcome.Unknown);
        PublishedEvents.Events.Should().BeEmpty();
        ((IHasDomainEvents)run.Tracked).DomainEvents.Should().ContainSingle(
            "an unknown outcome must not clear or publish the pending domain events");
    }

    [Fact]
    public async Task Unknown_outcome_can_leave_the_new_stamp_on_the_server()
    {
        var id = Guid.NewGuid();
        var run = await RunUnknownAsync(id, UnknownWorld.ContainsNewState);

        var row = ReadDoc(id)!;
        row.Name.Should().Be("mine", "the server committed the write even though the caller saw a failure");
        row.ConcurrencyStamp.Should().Be(
            run.Entity.ConcurrencyStamp,
            "in this world the in-memory stamp equals the committed stamp; stamp equality alone still " +
            "cannot tell the caller what happened");
        run.Outcome.Should().Be(UnitOfWorkTransactionOutcome.Unknown);
    }

    [Fact]
    public async Task Unknown_outcome_does_not_publish_committed_notification()
    {
        var id = Guid.NewGuid();
        // The harshest world: the server did commit, yet the caller must never observe a committed
        // notification for an outcome it cannot confirm.
        var run = await RunUnknownAsync(id, UnknownWorld.ContainsNewState);

        PublishedEvents.Events.Should().BeEmpty(
            "an unconfirmed commit must not emit post-commit notifications even when the server persisted");
        ((IHasDomainEvents)run.Tracked).DomainEvents.Should().ContainSingle(
            "the unpublished event queue must not be cleared by an unknown outcome");
        run.NotificationOutcome.Should().Be(UnitOfWorkNotificationOutcome.None);
    }

    [Fact]
    public async Task Unknown_outcome_recovery_uses_fresh_persistence_snapshot()
    {
        var id = Guid.NewGuid();
        var run = await RunUnknownAsync(id, UnknownWorld.RetainsOldState);

        ReadDoc(id)!.Name.Should().Be("before", "nothing may replay the abandoned business write automatically");

        await using (var recovery = await BeginWorkScopeAsync())
        {
            await recovery.UnitOfWorkScope.StartAsync();
            var repository = NewDocRepository(ResolveUnitOfWork(recovery.Scope));
            var fresh = await repository.GetAsync(id);
            fresh.Should().NotBeNull("recovery reads a fresh persistence snapshot");
            fresh!.ConcurrencyStamp.Should().Be("stamp-0", "the fresh read restores the trustworthy stamp");
            fresh.Name = "recovered";
            await repository.UpdateAsync(fresh);
            await recovery.UnitOfWorkScope.CompleteAsync();
            recovery.UnitOfWorkScope.TransactionOutcome.Should().Be(UnitOfWorkTransactionOutcome.Committed);
        }

        ReadDoc(id)!.Name.Should().Be("recovered", "only the re-read snapshot may commit after an unknown outcome");
        PublishedEvents.Events.Should().BeEmpty();
        ((IHasDomainEvents)run.Tracked).DomainEvents.Should().ContainSingle();
    }

    // B3 framing constraint: Begin/Start/Complete/Dispose must run inside one async frame, so the
    // scope lifecycle lives here and only the observable values escape to the caller.
    private async Task<UnknownRun> RunUnknownAsync(Guid id, UnknownWorld world)
    {
        Tenant.Id = "tenant-a";
        User = FixedCurrentUser.TenantMember(CurrentUser);
        SeedDoc(id, tenantId: "tenant-a", name: "before", stamp: "stamp-0");

        PalOrmProbeDoc entity;
        PalOrmProbeTracked tracked;
        UnitOfWorkTransactionOutcome outcome;
        UnitOfWorkNotificationOutcome notificationOutcome;

        await using (var work = await BeginWorkScopeAsync())
        {
            await work.UnitOfWorkScope.StartAsync();
            var repository = NewDocRepository(ResolveUnitOfWork(work.Scope));

            entity = (await repository.GetAsync(id))!;
            entity.Name = "mine";
            await repository.UpdateAsync(entity);
            entity.ConcurrencyStamp.Should().NotBe("stamp-0", "the repository rotates the in-memory stamp");

            tracked = new PalOrmProbeTracked { Id = Guid.NewGuid(), Title = "event-carrier" };
            tracked.AddDomainEvent(new PalOrmProbeEvent("must-not-publish", DateTime.UtcNow));
            var unitOfWork = (PalOrmUnitOfWork<PostgreSqlProvider>)work.UnitOfWorkScope.UnitOfWork;
            unitOfWork.TrackEntity(tracked);

            switch (world)
            {
                case UnknownWorld.RetainsOldState:
                    var backendPid = await unitOfWork.Session!.ScalarAsync<int>($"SELECT pg_backend_pid()");
                    await TerminateBackend(backendPid);
                    break;
                case UnknownWorld.ContainsNewState:
                    await unitOfWork.NativeTransaction!.CommitAsync();
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(world), world, null);
            }

            var complete = async () => await work.UnitOfWorkScope.CompleteAsync();
            await complete.Should().ThrowAsync<Exception>(
                "the settlement must not report success when the commit outcome cannot be confirmed");

            outcome = work.UnitOfWorkScope.TransactionOutcome;
            notificationOutcome = work.UnitOfWorkScope.NotificationOutcome;
            work.UnitOfWorkScope.TransactionOutcome.Should().Be(
                UnitOfWorkTransactionOutcome.Unknown,
                "a commit-phase failure without a confirmed outcome is unknown, never rolled back or committed");
            work.UnitOfWorkScope.State.Should().Be(UnitOfWorkState.Failed);
        }

        return new UnknownRun(entity, tracked, outcome, notificationOutcome);
    }

    private async Task TerminateBackend(int backendPid)
    {
        await using var connection = new NpgsqlConnection(Postgres);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT pg_terminate_backend(@pid)";
        command.Parameters.AddWithValue("pid", backendPid);
        await command.ExecuteScalarAsync();
    }

    private enum UnknownWorld
    {
        RetainsOldState,
        ContainsNewState
    }

    private sealed record UnknownRun(
        PalOrmProbeDoc Entity,
        PalOrmProbeTracked Tracked,
        UnitOfWorkTransactionOutcome Outcome,
        UnitOfWorkNotificationOutcome NotificationOutcome);
}
