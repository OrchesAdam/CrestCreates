using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Data.Abstractions;
using CrestCreates.Data.EFCore.DbContexts;
using CrestCreates.Data.EFCore.Repositories;
using CrestCreates.Domain.DomainEvents;
using CrestCreates.Domain.UnitOfWork;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Xunit;

namespace CrestCreates.OrmProviders.Tests;

/// <summary>
/// G4A-R6-01: the Commit Unknown outcome composed with entity concurrency stamps. A bounded outcome
/// double drives a real EF context, a real SQLite transaction and the real kernel so this suite can
/// construct the two possible persistence worlds without ADO-level interception:
/// the server retained the old row state, or the server already contains the new row state even
/// though the caller saw a commit failure. Together the cases prove that the in-memory stamp is not
/// authoritative commit evidence, that an unknown outcome never produces a committed notification,
/// and that recovery goes through a fresh persistence snapshot in a valid execution context with no
/// automatic replay of the original write. The stale entity is intentionally not required to fail
/// every retry: after an unknown outcome its stamp may equal the actually committed stamp.
/// </summary>
public class ConcurrencyStampOutcomeContractTests : IDisposable
{
    private readonly string _databasePath =
        Path.Combine(Path.GetTempPath(), $"crest-stamp-outcome-{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        foreach (var suffix in new[] { string.Empty, "-wal", "-shm" })
        {
            var path = _databasePath + suffix;
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    [Fact]
    public async Task UnknownOutcome_DatabaseRetainsOldStamp()
    {
        var id = Guid.NewGuid();
        var run = await RunUnknownAsync(id, CommitPersistenceWorld.RetainsOldState);

        using var verify = CreateContext();
        var row = await verify.StampedEntities.AsNoTracking().SingleAsync(item => item.Id == id);
        row.Name.Should().Be("before", "the unconfirmed commit retained the old row state");
        row.ConcurrencyStamp.Should().Be(run.PersistedStamp, "the server still holds the old stamp");

        run.Entity.ConcurrencyStamp.Should().NotBe(
            run.PersistedStamp,
            "the rotated in-memory stamp is not authoritative evidence that the commit happened");
        run.UnitOfWork.NotificationCalls.Should().Be(0);
        run.Publisher.Published.Should().BeEmpty();
        run.Entity.DomainEvents.Should().ContainSingle(
            "an unknown outcome must not clear or publish the pending domain events");

        run.Context.Dispose();
    }

    [Fact]
    public async Task UnknownOutcome_DatabaseContainsNewStamp()
    {
        var id = Guid.NewGuid();
        var run = await RunUnknownAsync(id, CommitPersistenceWorld.ContainsNewState);

        using var verify = CreateContext();
        var row = await verify.StampedEntities.AsNoTracking().SingleAsync(item => item.Id == id);
        row.Name.Should().Be("mine", "the server committed the write even though the caller saw a failure");
        row.ConcurrencyStamp.Should().Be(
            run.Entity.ConcurrencyStamp,
            "in this world the in-memory stamp equals the committed stamp; stamp equality alone still " +
            "cannot tell the caller what happened");

        run.UnitOfWork.NotificationCalls.Should().Be(0);
        run.Publisher.Published.Should().BeEmpty();

        run.Context.Dispose();
    }

    [Fact]
    public async Task UnknownOutcome_DoesNotPublishCommittedNotification()
    {
        var id = Guid.NewGuid();
        // The harshest world: the server did commit, yet the caller must never observe a committed
        // notification for an outcome it cannot confirm.
        var run = await RunUnknownAsync(id, CommitPersistenceWorld.ContainsNewState);

        run.Publisher.Published.Should().BeEmpty(
            "an unconfirmed commit must not emit post-commit notifications even when the server persisted");
        run.Entity.DomainEvents.Should().ContainSingle(
            "the unpublished event queue must not be cleared by an unknown outcome");
        run.UnitOfWork.NotificationCalls.Should().Be(0);

        run.Context.Dispose();
    }

    [Fact]
    public async Task UnknownOutcome_RecoveryUsesFreshPersistenceSnapshot()
    {
        var id = Guid.NewGuid();
        var run = await RunUnknownAsync(id, CommitPersistenceWorld.RetainsOldState);

        using (var between = CreateContext())
        {
            var row = await between.StampedEntities.AsNoTracking().SingleAsync(item => item.Id == id);
            row.Name.Should().Be("before", "nothing may replay the abandoned business write automatically");
        }

        using var recoveryContext = CreateContext();
        var recoveryAdapter = new EfCoreDbContextAdapter(recoveryContext);
        var recoveryRepository = new EfCoreRepository<EfCoreUnitOfWorkDatabaseTests.UowTestStampedEntity, Guid>(
            recoveryAdapter);
        var recoveryUnitOfWork = new CommitOutcomeUnitOfWork(
            recoveryContext, new RecordingDomainEventPublisher())
        {
            Outcome = CommitPersistenceWorld.ContainsNewState,
            ThrowFromCommit = false
        };
        var recoveryManager = new UnitOfWorkManager(new SingletonUnitOfWorkFactory(recoveryUnitOfWork));

        await using (var scope = recoveryManager.BeginScope())
        {
            await scope.StartAsync();
            var fresh = await recoveryRepository.GetAsync(id);
            fresh.Should().NotBeNull("recovery reads a fresh persistence snapshot");
            fresh!.ConcurrencyStamp.Should().Be(run.PersistedStamp, "the fresh read restores the trustworthy stamp");
            fresh.Name = "recovered";
            await recoveryRepository.UpdateAsync(fresh);
            await scope.CompleteAsync();
            scope.TransactionOutcome.Should().Be(UnitOfWorkTransactionOutcome.Committed);
        }

        using var verify = CreateContext();
        var recovered = await verify.StampedEntities.AsNoTracking().SingleAsync(item => item.Id == id);
        recovered.Name.Should().Be("recovered", "only the re-read snapshot may commit after an unknown outcome");

        run.Publisher.Published.Should().BeEmpty();
        run.UnitOfWork.NotificationCalls.Should().Be(0);
        run.Entity.DomainEvents.Should().ContainSingle();

        run.Context.Dispose();
    }

    private async Task<UnknownRun> RunUnknownAsync(Guid id, CommitPersistenceWorld world)
    {
        string persistedStamp;
        await using (var seed = CreateContext())
        {
            seed.StampedEntities.Add(new EfCoreUnitOfWorkDatabaseTests.UowTestStampedEntity(id, "before"));
            await seed.SaveChangesAsync();
            persistedStamp = seed.StampedEntities.AsNoTracking().Single(item => item.Id == id).ConcurrencyStamp;
        }

        var context = CreateContext();
        var adapter = new EfCoreDbContextAdapter(context);
        var repository = new EfCoreRepository<EfCoreUnitOfWorkDatabaseTests.UowTestStampedEntity, Guid>(adapter);
        var publisher = new RecordingDomainEventPublisher();
        var unitOfWork = new CommitOutcomeUnitOfWork(context, publisher)
        {
            Outcome = world,
            ThrowFromCommit = true
        };
        var manager = new UnitOfWorkManager(new SingletonUnitOfWorkFactory(unitOfWork));

        EfCoreUnitOfWorkDatabaseTests.UowTestStampedEntity entity;
        await using (var scope = manager.BeginScope())
        {
            await scope.StartAsync();
            entity = (await repository.GetAsync(id))!;
            entity.Name = "mine";
            await repository.UpdateAsync(entity);
            entity.AddDomainEvent(new StampOutcomeEvent(DateTime.UtcNow));

            var complete = async () => await scope.CompleteAsync();
            await complete.Should().ThrowAsync<InvalidOperationException>()
                .WithMessage("commit-outcome-unconfirmed");
            scope.TransactionOutcome.Should().Be(
                UnitOfWorkTransactionOutcome.Unknown,
                "a commit-phase failure without a confirmed outcome is unknown, never rolled back or committed");
            scope.State.Should().Be(UnitOfWorkState.Failed);
        }

        return new UnknownRun(context, entity, unitOfWork, publisher, persistedStamp);
    }

    private sealed record UnknownRun(
        EfCoreUnitOfWorkDatabaseTests.UowTestDbContext Context,
        EfCoreUnitOfWorkDatabaseTests.UowTestStampedEntity Entity,
        CommitOutcomeUnitOfWork UnitOfWork,
        RecordingDomainEventPublisher Publisher,
        string PersistedStamp);

    private EfCoreUnitOfWorkDatabaseTests.UowTestDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<EfCoreUnitOfWorkDatabaseTests.UowTestDbContext>()
            .UseSqlite($"Data Source={_databasePath}")
            .Options;
        var context = new EfCoreUnitOfWorkDatabaseTests.UowTestDbContext(options);
        context.Database.EnsureCreated();
        return context;
    }

    public sealed class StampOutcomeEvent : IDomainEvent
    {
        public StampOutcomeEvent(DateTime occurredOn) => OccurredOn = occurredOn;

        public DateTime OccurredOn { get; }
    }

    private sealed class RecordingDomainEventPublisher : IDomainEventPublisher
    {
        public List<IDomainEvent> Published { get; } = new();

        public Task PublishAsync(IDomainEvent domainEvent, CancellationToken cancellationToken = default)
        {
            Published.Add(domainEvent);
            return Task.CompletedTask;
        }

        public Task PublishAsync<TEvent>(TEvent domainEvent, CancellationToken cancellationToken = default)
            where TEvent : IDomainEvent
            => PublishAsync((IDomainEvent)domainEvent, cancellationToken);
    }

    private sealed class SingletonUnitOfWorkFactory : IUnitOfWorkFactory
    {
        private readonly IUnitOfWork _unitOfWork;

        public SingletonUnitOfWorkFactory(IUnitOfWork unitOfWork) => _unitOfWork = unitOfWork;

        public IUnitOfWork Create(OrmProvider provider) => _unitOfWork;
    }

    /// <summary>The two worlds a dispatched-but-unconfirmed COMMIT can leave on the server.</summary>
    private enum CommitPersistenceWorld
    {
        RetainsOldState,
        ContainsNewState
    }

    /// <summary>
    /// Outcome double over a real EF context transaction: SaveChanges really flushes inside the
    /// transaction; the commit phase settles the real transaction into the requested world and then
    /// reports an unconfirmed outcome exactly like a lost COMMIT acknowledgement would.
    /// </summary>
    private sealed class CommitOutcomeUnitOfWork : IUnitOfWork, IUnitOfWorkCommittedNotifier, IUnitOfWorkAbandonable
    {
        private readonly EfCoreUnitOfWorkDatabaseTests.UowTestDbContext _context;
        private readonly IDomainEventPublisher _publisher;
        private IDbContextTransaction? _transaction;
        private bool _settled;

        public CommitOutcomeUnitOfWork(
            EfCoreUnitOfWorkDatabaseTests.UowTestDbContext context, IDomainEventPublisher publisher)
        {
            _context = context;
            _publisher = publisher;
        }

        public CommitPersistenceWorld Outcome { get; init; }

        public bool ThrowFromCommit { get; init; }

        public int NotificationCalls { get; private set; }

        public async Task BeginTransactionAsync(
            UnitOfWorkBeginOptions options, CancellationToken cancellationToken = default)
        {
            _transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
        }

        public async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
            => await _context.SaveChangesAsync(cancellationToken);

        public async Task CommitTransactionAsync(CancellationToken cancellationToken = default)
        {
            var transaction = _transaction
                ?? throw new InvalidOperationException("no transaction");

            switch (Outcome)
            {
                case CommitPersistenceWorld.ContainsNewState:
                    await transaction.CommitAsync(cancellationToken);
                    break;
                case CommitPersistenceWorld.RetainsOldState:
                    await transaction.RollbackAsync(cancellationToken);
                    break;
                default:
                    await transaction.CommitAsync(cancellationToken);
                    break;
            }

            _settled = true;
            if (ThrowFromCommit)
            {
                throw new InvalidOperationException("commit-outcome-unconfirmed");
            }
        }

        public async Task RollbackTransactionAsync(CancellationToken cancellationToken = default)
        {
            if (_transaction is null || _settled)
            {
                return;
            }

            try
            {
                await _transaction.RollbackAsync(cancellationToken);
            }
            catch (InvalidOperationException)
            {
                // The scenario already settled the real transaction; the kernel's cleanup must not
                // rewrite the recorded unknown outcome.
            }

            _settled = true;
        }

        public async Task PublishCommittedNotificationsAsync(CancellationToken cancellationToken = default)
        {
            NotificationCalls++;
            foreach (var entry in _context.ChangeTracker.Entries<IHasDomainEvents>())
            {
                foreach (var domainEvent in entry.Entity.DomainEvents)
                {
                    await _publisher.PublishAsync(domainEvent, cancellationToken);
                }

                entry.Entity.ClearDomainEvents();
            }
        }

        public void AbandonPendingWork()
        {
            RollbackTransactionAsync().GetAwaiter().GetResult();
        }

        public void Dispose()
        {
            _transaction?.Dispose();
        }
    }
}
