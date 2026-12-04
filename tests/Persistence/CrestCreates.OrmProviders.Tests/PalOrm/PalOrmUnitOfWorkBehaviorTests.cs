using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Data.Abstractions;
using CrestCreates.Data.PalORM.UnitOfWork;
using CrestCreates.Domain.DomainEvents;
using CrestCreates.Domain.Entities;
using CrestCreates.Domain.UnitOfWork;
using FluentAssertions;
using PalORM;
using PalORM.PostgreSql;
using Xunit;

namespace CrestCreates.OrmProviders.Tests.PalOrm;

/// <summary>
/// PalORM UoW Provider 无数据库行为契约（Issue #197 P2）：
/// 零跟踪 Provider 的 flush/提交/回滚/终结/域事件职责，全部无需真实数据库即可判别。
/// </summary>
public class PalOrmUnitOfWorkBehaviorTests
{
    private static readonly DbOptions Options = new()
    {
        ConnectionString = "Host=127.0.0.1;Port=1;Database=never_connected;Username=probe;Password=probe"
    };

    [Fact]
    public async Task SaveChanges_reports_zero_because_palorm_executes_writes_immediately()
    {
        var unitOfWork = CreateUnitOfWork();

        var affected = await unitOfWork.SaveChangesAsync();

        affected.Should().Be(0, "PalORM is a zero-tracking provider: there is no deferred change set to flush");
    }

    [Fact]
    public async Task Commit_without_started_transaction_fails_deterministically()
    {
        var unitOfWork = CreateUnitOfWork();

        var act = async () => await unitOfWork.CommitTransactionAsync();

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*No transaction*");
    }

    [Fact]
    public async Task Rollback_without_started_transaction_is_a_noop()
    {
        var unitOfWork = CreateUnitOfWork();

        await unitOfWork.RollbackTransactionAsync();

        unitOfWork.Session.Should().BeNull();
    }

    [Fact]
    public void Managed_resource_properties_are_exposed_before_the_transaction_starts()
    {
        var unitOfWork = CreateUnitOfWork();

        unitOfWork.ManagedResourceKind.Should().Be(typeof(DataSession<PostgreSqlProvider>).FullName);
        unitOfWork.ManagedResourceConnectionString.Should().Be(Options.ConnectionString);
        unitOfWork.ManagedResourceContext.Should().BeNull("no session exists before the transaction starts");
        unitOfWork.ManagedTransactionHandle.Should().BeNull("no transaction exists before the transaction starts");
    }

    [Fact]
    public async Task Tracked_domain_events_are_published_once_after_commit_and_cleared()
    {
        var publisher = new RecordingDomainEventPublisher();
        var unitOfWork = CreateUnitOfWork(publisher);
        var first = new ProbeEntity();
        first.AddDomainEvent(new ProbeEvent("a"));
        first.AddDomainEvent(new ProbeEvent("b"));

        unitOfWork.TrackEntity(first);
        unitOfWork.TrackEntity(first); // 同一实例去重
        first.DomainEvents.Should().HaveCount(2, "tracking must not mutate the pending event queue");

        await unitOfWork.PublishCommittedNotificationsAsync();

        publisher.Published.Should().Equal("a", "b");
        first.DomainEvents.Should().BeEmpty("published events are cleared from the entity");

        await unitOfWork.PublishCommittedNotificationsAsync();
        publisher.Published.Should().Equal(new[] { "a", "b" }, "publishing twice must not duplicate");
    }

    [Fact]
    public async Task Entities_without_domain_events_are_not_tracked()
    {
        var publisher = new RecordingDomainEventPublisher();
        var unitOfWork = CreateUnitOfWork(publisher);
        var entity = new ProbeEntity();

        unitOfWork.TrackEntity(entity);
        await unitOfWork.PublishCommittedNotificationsAsync();

        publisher.Published.Should().BeEmpty();
    }

    [Fact]
    public async Task Publish_failure_preserves_pending_events_and_allows_retry()
    {
        var publisher = new RecordingDomainEventPublisher { FailNext = true };
        var unitOfWork = CreateUnitOfWork(publisher);
        var entity = new ProbeEntity();
        entity.AddDomainEvent(new ProbeEvent("retry-me"));
        unitOfWork.TrackEntity(entity);

        var act = async () => await unitOfWork.PublishCommittedNotificationsAsync();

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("publisher failure");
        entity.DomainEvents.Should().HaveCount(1, "a failed publish must not clear the pending event queue");

        await unitOfWork.PublishCommittedNotificationsAsync();
        publisher.Published.Should().Equal("retry-me");
        entity.DomainEvents.Should().BeEmpty();
    }

    [Fact]
    public void Abandon_without_a_transaction_is_idempotent_and_clears_tracking()
    {
        var unitOfWork = CreateUnitOfWork();

        unitOfWork.AbandonPendingWork();
        unitOfWork.AbandonPendingWork();

        unitOfWork.Session.Should().BeNull();
    }

    [Fact]
    public void Dispose_is_idempotent()
    {
        var unitOfWork = CreateUnitOfWork();

        unitOfWork.Dispose();
        unitOfWork.Dispose();
    }

    [Fact]
    public async Task Begin_failure_leaves_no_half_open_session_and_allows_retry()
    {
        var unitOfWork = new PalOrmUnitOfWork<PostgreSqlProvider>(
            Options with
            {
                ConnectionString = "Host=127.0.0.1;Port=1;Database=never_connected;Username=probe;Password=probe",
                ConnectionTimeout = TimeSpan.FromSeconds(2),
                MaxRetries = 0,
                CircuitBreakerThreshold = 0
            },
            new RecordingDomainEventPublisher());

        var first = async () => await unitOfWork.BeginTransactionAsync(new UnitOfWorkBeginOptions());

        await first.Should().ThrowAsync<Exception>();
        unitOfWork.Session.Should().BeNull("a failed start must not leave a half-open managed session");

        var second = async () => await unitOfWork.BeginTransactionAsync(new UnitOfWorkBeginOptions());
        var thrown = (await second.Should().ThrowAsync<Exception>()).Which;
        thrown.Message.Should().NotContain(
            "already in progress",
            "the failure must leave a clean state so a retry attempts a fresh connection instead of failing on stale ownership");

        unitOfWork.Dispose();
    }

    private static PalOrmUnitOfWork<PostgreSqlProvider> CreateUnitOfWork(IDomainEventPublisher? publisher = null)
        => new(Options, publisher ?? new RecordingDomainEventPublisher());

    private sealed class ProbeEntity : Entity<Guid>
    {
        public ProbeEntity()
        {
            Id = Guid.NewGuid();
        }
    }

    private sealed class ProbeEvent : DomainEvent
    {
        public ProbeEvent(string name)
        {
            Name = name;
        }

        public string Name { get; }
    }

    private sealed class RecordingDomainEventPublisher : IDomainEventPublisher
    {
        public List<string> Published { get; } = new();

        public bool FailNext { get; set; }

        public Task PublishAsync(IDomainEvent domainEvent, CancellationToken cancellationToken = default)
        {
            if (FailNext)
            {
                FailNext = false;
                throw new InvalidOperationException("publisher failure");
            }

            Published.Add(((ProbeEvent)domainEvent).Name);
            return Task.CompletedTask;
        }

        public Task PublishAsync<TEvent>(TEvent domainEvent, CancellationToken cancellationToken = default)
            where TEvent : IDomainEvent
            => PublishAsync((IDomainEvent)domainEvent, cancellationToken);
    }
}
