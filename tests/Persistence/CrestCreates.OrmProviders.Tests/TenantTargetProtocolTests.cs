using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Data.EFCore;
using CrestCreates.Data.EFCore.MultiTenancy;
using CrestCreates.Data.TenantTarget;
using CrestCreates.MultiTenancy.Abstract;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace CrestCreates.OrmProviders.Tests;

/// <summary>
/// S1 platform protocol suite: lease/rebind mutual exclusion, close-on-verification-failure,
/// single directory connection, try-boundary cleanup, pre-open structural binding, and
/// quoted-schema fidelity. Uses Sqlite connections with a scripted dialect; real PostgreSQL
/// session semantics are covered by the native fixture gate.
/// </summary>
public class TenantTargetProtocolTests
{
    private static readonly Guid TenantId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private const string TargetConnectionString = "Data Source=target";
    private const string ReservedKey = "identity|Data Source=target|schema_a";

    [Fact]
    public async Task Guard_holds_directory_lock_for_the_lease_and_releases_it_on_disposal()
    {
        var harness = new Harness();
        harness.SeedReservation(TargetConnectionString, harness.Dialect.SessionIdentity);
        await using var target = harness.CreateTargetContext();

        var lease = await harness.Guard.AcquireAsync(target, TenantId);

        lease.Should().NotBeNull();
        harness.Dialect.LockHeld.Should().BeTrue();
        target.Database.GetDbConnection().State.Should().Be(ConnectionState.Open);

        await lease!.DisposeAsync();

        harness.Dialect.LockHeld.Should().BeFalse();
        harness.Factory.Connections.Single().Disposed.Should().BeTrue();
        target.Database.GetDbConnection().State.Should().Be(ConnectionState.Closed);
    }

    [Fact]
    public async Task Guard_uses_one_directory_connection_for_lock_and_reservation_read()
    {
        var harness = new Harness();
        harness.SeedReservation(TargetConnectionString, harness.Dialect.SessionIdentity);
        await using var target = harness.CreateTargetContext();

        var lease = await harness.Guard.AcquireAsync(target, TenantId);

        harness.Factory.Created.Should().Be(1);
        var directoryConnection = harness.Factory.Connections.Single();
        harness.Dialect.LockConnection.Should().BeSameAs(directoryConnection);
        harness.Directory.LastReadConnection.Should().BeSameAs(directoryConnection);

        await lease!.DisposeAsync();
    }

    [Fact]
    public async Task Guard_waits_for_the_shared_directory_lock_before_acquiring()
    {
        var harness = new Harness();
        harness.SeedReservation(TargetConnectionString, harness.Dialect.SessionIdentity);
        await using var target = harness.CreateTargetContext();
        await harness.Dialect.HoldLockForTestAsync();

        var acquiring = harness.Guard.AcquireAsync(target, TenantId).AsTask();
        await Task.Delay(100);
        acquiring.IsCompleted.Should().BeFalse("the lease must serialize behind the directory lock");

        harness.Dialect.ReleaseLock();
        var lease = await acquiring;
        lease.Should().NotBeNull();
        await lease!.DisposeAsync();
    }

    [Fact]
    public async Task Guard_releases_directory_when_lock_acquisition_fails()
    {
        var harness = new Harness();
        harness.SeedReservation(TargetConnectionString, harness.Dialect.SessionIdentity);
        harness.Dialect.LockError = new InvalidOperationException("lock denied");
        await using var target = harness.CreateTargetContext();

        var act = async () => await harness.Guard.AcquireAsync(target, TenantId);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("lock denied");
        harness.Factory.Connections.Single().Disposed.Should().BeTrue();
        target.Database.GetDbConnection().State.Should().Be(ConnectionState.Closed);
    }

    [Fact]
    public async Task Guard_closes_owned_target_connection_when_session_identity_mismatches()
    {
        var harness = new Harness();
        harness.SeedReservation(TargetConnectionString, ReservedKey);
        harness.Dialect.SessionIdentity = "identity|other_db|schema_a";
        await using var target = harness.CreateTargetContext();

        var act = async () => await harness.Guard.AcquireAsync(target, TenantId);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*does not match its reserved target*");
        target.Database.GetDbConnection().State.Should().Be(ConnectionState.Closed);
        harness.Factory.Connections.Single().Disposed.Should().BeTrue();
        harness.Dialect.LockHeld.Should().BeFalse();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Guard_keeps_caller_opened_target_open_on_lease_release_or_mismatch(bool mismatch)
    {
        var harness = new Harness();
        harness.SeedReservation(TargetConnectionString, ReservedKey);
        await using var target = harness.CreateTargetContext();
        var connection = target.Database.GetDbConnection();
        await connection.OpenAsync();

        if (mismatch)
        {
            harness.Dialect.SessionIdentity = "identity|other_db|schema_a";
            var act = async () => await harness.Guard.AcquireAsync(target, TenantId);
            await act.Should().ThrowAsync<InvalidOperationException>()
                .WithMessage("*does not match its reserved target*");
        }
        else
        {
            var lease = await harness.Guard.AcquireAsync(target, TenantId);
            await lease!.DisposeAsync();
        }

        connection.State.Should().Be(ConnectionState.Open);
        harness.Factory.Connections.Single().Disposed.Should().BeTrue();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Guard_cleans_up_after_close_and_transaction_errors_preserving_the_acquisition_failure(bool canceled)
    {
        var harness = new Harness();
        harness.SeedReservation(TargetConnectionString, ReservedKey);
        harness.Factory.TransactionDisposeError = new InvalidOperationException("transaction disposal failed");
        using var cancellation = new CancellationTokenSource();
        Exception failure = canceled
            ? new OperationCanceledException(cancellation.Token)
            : new InvalidOperationException("session verification failed");
        harness.Dialect.SessionReadError = failure;
        await using var targetConnection = new TrackingSqliteConnection(TargetConnectionString, harness.Dialect)
        {
            AsyncCloseError = new InvalidOperationException("target close failed"),
        };
        var guard = new TenantDatabaseTargetGuard(harness.Directory, harness.Dialect, harness.Factory);

        var exception = await Record.ExceptionAsync(async () =>
        {
            await guard.AcquireAsync(TargetConnectionString, targetConnection, TenantId, cancellation.Token);
        });

        exception.Should().BeSameAs(failure);
        targetConnection.AsyncCloseAttempts.Should().Be(1);
        targetConnection.State.Should().Be(ConnectionState.Closed);
        var directoryConnection = harness.Factory.Connections.Single();
        directoryConnection.TransactionDisposeAttempts.Should().Be(1);
        directoryConnection.Disposed.Should().BeTrue();
        harness.Dialect.LockHeld.Should().BeFalse();
    }

    [Fact]
    public async Task Lease_releases_directory_and_owned_target_after_transaction_disposal_fails()
    {
        var harness = new Harness();
        harness.SeedReservation(TargetConnectionString, ReservedKey);
        var cleanupFailure = new InvalidOperationException("transaction disposal failed");
        harness.Factory.TransactionDisposeError = cleanupFailure;
        harness.Factory.ConnectionDisposeError = new InvalidOperationException("directory disposal failed");
        await using var target = harness.CreateTargetContext();
        var lease = await harness.Guard.AcquireAsync(target, TenantId);

        var exception = await Record.ExceptionAsync(async () => await lease!.DisposeAsync());

        exception.Should().BeSameAs(cleanupFailure);
        var directoryConnection = harness.Factory.Connections.Single();
        directoryConnection.TransactionDisposeAttempts.Should().Be(1);
        directoryConnection.Disposed.Should().BeTrue();
        harness.Dialect.LockHeld.Should().BeFalse();
        target.Database.GetDbConnection().State.Should().Be(ConnectionState.Closed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Migrator_releases_all_leases_before_context_and_keeps_the_original_outcome(bool canceled)
    {
        var released = new List<string>();
        using var cancellation = new CancellationTokenSource();
        Exception failure = canceled
            ? new OperationCanceledException(cancellation.Token)
            : new InvalidOperationException("baseline failed");
        var dbContext = new FailingMigrationContext(new DbContextOptionsBuilder<FailingMigrationContext>().Options)
        {
            BaselineFailure = failure,
            DisposalOrder = released
        };
        var migrator = new EfCoreTenantSchemaMigrator(
            _ => dbContext,
            NullLogger<EfCoreTenantSchemaMigrator>.Instance,
            [CreateGuard("first", failOnRelease: false), CreateGuard("second", failOnRelease: true)]);
        var initialization = new TenantInitializationContext { TenantId = TenantId, ConnectionString = TargetConnectionString };

        var migration = migrator.RunAsync(initialization, cancellation.Token);
        if (canceled)
        {
            var exception = await Record.ExceptionAsync(() => migration);
            exception.Should().BeSameAs(failure);
            migration.IsCanceled.Should().BeTrue();
        }
        else
        {
            var result = await migration;
            result.Success.Should().BeFalse();
            result.Error.Should().Be(failure.Message);
        }

        released.Should().Equal("second", "first", "context");

        ITenantMigrationTargetGuard CreateGuard(string name, bool failOnRelease)
        {
            var lease = new Mock<IAsyncDisposable>();
            lease.Setup(resource => resource.DisposeAsync()).Returns(() =>
            {
                released.Add(name);
                return failOnRelease
                    ? ValueTask.FromException(new InvalidOperationException("lease disposal failed"))
                    : ValueTask.CompletedTask;
            });
            var guard = new Mock<ITenantMigrationTargetGuard>(MockBehavior.Strict);
            guard.Setup(targetGuard => targetGuard.AcquireAsync(dbContext, TenantId, cancellation.Token))
                .Returns(ValueTask.FromResult<IAsyncDisposable?>(lease.Object));
            return guard.Object;
        }
    }

    [Fact]
    public async Task Guard_rejects_missing_reservation_without_opening_the_target()
    {
        var harness = new Harness();
        await using var target = harness.CreateTargetContext();

        var act = async () => await harness.Guard.AcquireAsync(target, TenantId);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*no database target reservation*");
        target.Database.GetDbConnection().State.Should().Be(ConnectionState.Closed);
        harness.Factory.Connections.Single().Disposed.Should().BeTrue();
    }

    [Fact]
    public async Task Guard_rejects_structural_mismatch_before_opening_the_target()
    {
        var harness = new Harness();
        harness.SeedReservation("Data Source=other", harness.Dialect.SessionIdentity);
        await using var target = harness.CreateTargetContext();

        var act = async () => await harness.Guard.AcquireAsync(target, TenantId);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*does not match its configured target*");
        target.Database.GetDbConnection().State.Should().Be(ConnectionState.Closed);
        harness.Dialect.SessionReads.Should().Be(0);
    }

    [Fact]
    public async Task Interceptor_closes_connection_when_opened_session_mismatches_async()
    {
        var harness = new Harness();
        harness.SeedReservation(TargetConnectionString, ReservedKey);
        harness.Dialect.SessionIdentity = "identity|other_db|schema_a";
        await using var target = harness.CreateTargetContext(withInterceptor: true);

        var act = async () => await target.Database.OpenConnectionAsync();

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*does not match its reserved target*");
        target.Database.GetDbConnection().State.Should().Be(
            ConnectionState.Closed, "a failed verification must not leave a reusable unverified session");

        harness.Dialect.SessionIdentity = ReservedKey;
        await target.Database.OpenConnectionAsync();
        harness.Dialect.SessionReads.Should().Be(2, "the next open re-runs the whole protocol");
    }

    [Fact]
    public void Interceptor_closes_connection_when_opened_session_mismatches_sync()
    {
        var harness = new Harness();
        harness.SeedReservation(TargetConnectionString, ReservedKey);
        harness.Dialect.SessionIdentity = "identity|other_db|schema_a";
        using var target = harness.CreateTargetContext(withInterceptor: true);

        var act = () => target.Database.OpenConnection();

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*does not match its reserved target*");
        target.Database.GetDbConnection().State.Should().Be(ConnectionState.Closed);
    }

    [Fact]
    public async Task Interceptor_closes_connection_when_session_read_fails_or_is_cancelled()
    {
        var harness = new Harness();
        harness.SeedReservation(TargetConnectionString, harness.Dialect.SessionIdentity);
        harness.Dialect.SessionReadError = new OperationCanceledException();
        await using var target = harness.CreateTargetContext(withInterceptor: true);

        var act = async () => await target.Database.OpenConnectionAsync();

        await act.Should().ThrowAsync<OperationCanceledException>();
        target.Database.GetDbConnection().State.Should().Be(ConnectionState.Closed);
    }

    [Fact]
    public async Task Open_verification_failure_is_not_masked_by_a_close_failure()
    {
        var harness = new Harness();
        harness.SeedReservation(TargetConnectionString, ReservedKey);
        harness.Dialect.SessionIdentity = "identity|other_db|schema_a";
        await using var connection = new TrackingSqliteConnection(TargetConnectionString, harness.Dialect)
        {
            CloseError = new InvalidOperationException("close failed")
        };
        var protocol = new TestProtocol(harness.Directory, harness.Dialect, TenantId);
        await protocol.OnOpeningAsync(connection);

        var act = async () => await protocol.OnOpenedAsync(connection);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*does not match its reserved target*");
        harness.Dialect.SessionReads.Should().Be(1, "the opened verification must have run");
        connection.CloseFailedOnce.Should().BeTrue("the protocol must have attempted the close");
    }

    [Fact]
    public void Open_verification_failure_is_not_masked_by_a_close_failure_sync()
    {
        var harness = new Harness();
        harness.SeedReservation(TargetConnectionString, ReservedKey);
        harness.Dialect.SessionIdentity = "identity|other_db|schema_a";
        using var connection = new TrackingSqliteConnection(TargetConnectionString, harness.Dialect)
        {
            CloseError = new InvalidOperationException("close failed")
        };
        var protocol = new TestProtocol(harness.Directory, harness.Dialect, TenantId);
        protocol.OnOpening(connection);

        var act = () => protocol.OnOpened(connection);

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*does not match its reserved target*");
        harness.Dialect.SessionReads.Should().Be(1, "the opened verification must have run");
        connection.CloseFailedOnce.Should().BeTrue("the protocol must have attempted the close");
    }

    [Fact]
    public async Task Interceptor_rejects_rebound_connection_before_opening()
    {
        var harness = new Harness();
        harness.SeedReservation("Data Source=other", harness.Dialect.SessionIdentity);
        await using var target = harness.CreateTargetContext(withInterceptor: true);

        var act = async () => await target.Database.OpenConnectionAsync();

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*does not match its configured target*");
        target.Database.GetDbConnection().State.Should().Be(ConnectionState.Closed);
        harness.Dialect.SessionReads.Should().Be(0, "Opening must refuse before the connection reaches the target");
    }

    [Fact]
    public async Task Interceptor_preserves_quoted_schema_case_in_structural_binding()
    {
        var harness = new Harness();
        harness.Dialect.StructuralKey = _ => "host|0|db|MixedCase";
        harness.SeedReservation(TargetConnectionString, "identity|db|MixedCase");
        harness.Dialect.SessionIdentity = "identity|db|MixedCase";
        await using var target = harness.CreateTargetContext(withInterceptor: true);

        await target.Database.OpenConnectionAsync();
        target.Database.GetDbConnection().State.Should().Be(ConnectionState.Open);
    }

    [Fact]
    public async Task Interceptor_rejects_case_normalized_reservation_key_before_opening()
    {
        var harness = new Harness();
        harness.Dialect.StructuralKey = _ => "host|0|db|MixedCase";
        harness.SeedReservation(TargetConnectionString, "identity|db|mixedcase");
        await using var target = harness.CreateTargetContext(withInterceptor: true);

        var act = async () => await target.Database.OpenConnectionAsync();

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*no longer matches its reservation*");
        harness.Dialect.SessionReads.Should().Be(0);
    }

    [Fact]
    public async Task Interceptor_skips_validation_when_consumer_hook_declines()
    {
        var harness = new Harness();
        await using var target = harness.CreateTargetContext(withInterceptor: true, resolveTenant: false);

        await target.Database.OpenConnectionAsync();

        harness.Dialect.SessionReads.Should().Be(0);
        target.Database.GetDbConnection().State.Should().Be(ConnectionState.Open);
    }

    [Fact]
    public async Task Reserve_serializes_behind_the_shared_directory_lock()
    {
        var harness = new Harness();
        await harness.Dialect.HoldLockForTestAsync();

        var reserving = harness.Directory.ReserveAsync(TenantId, TargetConnectionString);
        await Task.Delay(100);
        reserving.IsCompleted.Should().BeFalse("rebinds share the migration lease lock");

        harness.Dialect.ReleaseLock();
        var key = await reserving;
        key.Should().Be(ReservedKey);
        harness.Dialect.LockHeld.Should().BeFalse();
    }

    [Fact]
    public async Task Reserve_rejects_conflict_with_another_tenant_and_allows_rebind_under_lock()
    {
        var harness = new Harness();
        await harness.Directory.ReserveAsync(TenantId, TargetConnectionString);

        var other = Guid.Parse("22222222-2222-2222-2222-222222222222");
        var conflict = async () => await harness.Directory.ReserveAsync(other, TargetConnectionString);
        await conflict.Should().ThrowAsync<InvalidOperationException>();

        harness.Dialect.ManagedKey = "identity|db|schema_b";
        var rebound = await harness.Directory.ReserveAsync(TenantId, "Data Source=rebound");
        rebound.Should().Be("identity|db|schema_b");
        (await harness.Directory.GetTargetAsync(TenantId))!.Key.Should().Be("identity|db|schema_b");
    }

    [Fact]
    public async Task Deactivation_keeps_the_reservation_sticky_without_touching_the_target()
    {
        var harness = new Harness();
        var key = await harness.Directory.ReserveAsync(TenantId, TargetConnectionString);
        var createdBefore = harness.Factory.Created;

        harness.Directory.Deactivate(TenantId);

        var target = await harness.Directory.GetTargetAsync(TenantId);
        target!.IsActive.Should().BeFalse();
        target.Key.Should().Be(key, "deactivation never releases the reserved target");
        harness.Factory.Created.Should().Be(createdBefore);
    }

    private sealed class Harness
    {
        public ScriptedDialect Dialect { get; } = new();
        public TestConnectionFactory Factory { get; }
        public MemoryDirectory Directory { get; }
        public EfCoreTenantMigrationTargetGuard Guard { get; }

        public Harness()
        {
            Factory = new TestConnectionFactory(Dialect);
            Directory = new MemoryDirectory(Factory, Dialect);
            Guard = new EfCoreTenantMigrationTargetGuard(
                new TenantDatabaseTargetGuard(Directory, Dialect, Factory));
        }

        public void SeedReservation(string connectionString, string key) =>
            Directory.Seed(new TenantDatabaseTarget(TenantId, "tenant", connectionString, key, true));

        public TargetContext CreateTargetContext(bool withInterceptor = false, bool resolveTenant = true)
        {
            var builder = new DbContextOptionsBuilder<TargetContext>()
                .UseSqlite(TargetConnectionString);
            if (withInterceptor)
            {
                builder.AddInterceptors(new TenantDatabaseConnectionInterceptor(
                    new TestProtocol(Directory, Dialect, resolveTenant ? TenantId : null)));
            }

            return new TargetContext(builder.Options);
        }
    }

    public sealed class TargetContext(DbContextOptions<TargetContext> options) : DbContext(options);

    internal sealed class FailingMigrationContext(DbContextOptions<FailingMigrationContext> options)
        : DbContext(options), ILegacyDatabaseMigrationBaseline
    {
        public Exception BaselineFailure { get; init; } = null!;
        public List<string> DisposalOrder { get; init; } = [];

        public Task ApplyAsync(DbContext dbContext, CancellationToken cancellationToken = default) =>
            Task.FromException(BaselineFailure);

        public override async ValueTask DisposeAsync()
        {
            DisposalOrder.Add("context");
            await base.DisposeAsync();
            throw new InvalidOperationException("context disposal failed");
        }
    }

    private sealed class TestProtocol(
        ITenantDatabaseTargetDirectory directory,
        ITenantDatabaseDialect dialect,
        Guid? tenantId) : TenantDatabaseConnectionProtocol(directory, dialect)
    {
        protected override bool TryResolveTenant(string connectionString, out Guid resolved)
        {
            resolved = tenantId ?? default;
            return tenantId.HasValue;
        }
    }

    public sealed class ScriptedDialect : ITenantDatabaseDialect
    {
        private readonly SemaphoreSlim _gate = new(1, 1);

        public Func<string, string> StructuralKey { get; set; } = cs => $"host|0|{cs}|schema_a";
        public string ManagedKey { get; set; } = ReservedKey;
        public string SessionIdentity { get; set; } = ReservedKey;
        public Exception? SessionReadError { get; set; }
        public Exception? LockError { get; set; }
        public DbConnection? LockConnection { get; private set; }
        public int SessionReads;
        public bool LockHeld => _gate.CurrentCount == 0;

        public string CreateStructuralKey(string connectionString) => StructuralKey(connectionString);

        public string NormalizeSchema(string schema) => schema.ToLowerInvariant();

        public Task<string> ResolveManagedTargetAsync(string connectionString, CancellationToken cancellationToken = default) =>
            Task.FromResult(ManagedKey);

        public async Task AcquireDirectoryLockAsync(DbConnection directoryConnection, CancellationToken cancellationToken = default)
        {
            if (LockError is not null)
            {
                throw LockError;
            }

            await _gate.WaitAsync(cancellationToken);
            LockConnection = directoryConnection;
        }

        public Task<string> ReadSessionIdentityAsync(DbConnection connection, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref SessionReads);
            cancellationToken.ThrowIfCancellationRequested();
            if (SessionReadError is not null)
            {
                throw SessionReadError;
            }

            return Task.FromResult(SessionIdentity);
        }

        public string ReadSessionIdentity(DbConnection connection)
        {
            Interlocked.Increment(ref SessionReads);
            if (SessionReadError is not null)
            {
                throw SessionReadError;
            }

            return SessionIdentity;
        }

        public Task HoldLockForTestAsync() => _gate.WaitAsync();

        public void ReleaseLock()
        {
            LockConnection = null;
            _gate.Release();
        }
    }

    private sealed class TestConnectionFactory(ScriptedDialect dialect) : ITenantDatabaseDirectoryContextFactory
    {
        public int Created;
        public List<TrackingSqliteConnection> Connections { get; } = new();
        public Exception? TransactionDisposeError { get; set; }
        public Exception? ConnectionDisposeError { get; set; }

        public DbConnection CreateConnection()
        {
            Created++;
            var connection = new TrackingSqliteConnection("Data Source=:memory:", dialect)
            {
                TransactionDisposeError = TransactionDisposeError,
                DisposeError = ConnectionDisposeError,
            };
            Connections.Add(connection);
            return connection;
        }
    }

    public sealed class TrackingSqliteConnection(string connectionString, ScriptedDialect dialect)
        : SqliteConnection(connectionString)
    {
        public bool Disposed { get; private set; }
        public int AsyncCloseAttempts { get; private set; }
        public int TransactionDisposeAttempts { get; private set; }
        public Exception? TransactionDisposeError { get; init; }
        public Exception? DisposeError { get; init; }
        public Exception? AsyncCloseError { get; init; }
        public Exception? CloseError { get; init; }
        public bool CloseFailedOnce => _closeFailedOnce;
        private bool _closeFailedOnce;

        protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel)
        {
            var transaction = base.BeginDbTransaction(isolationLevel);
            if (TransactionDisposeError is not { } failure)
            {
                return transaction;
            }

            var trackedTransaction = new Mock<DbTransaction>(MockBehavior.Strict);
            trackedTransaction.Setup(resource => resource.DisposeAsync()).Returns(async () =>
            {
                TransactionDisposeAttempts++;
                await transaction.DisposeAsync();
                throw failure;
            });
            return trackedTransaction.Object;
        }

        public override Task CloseAsync()
        {
            AsyncCloseAttempts++;
            Close();
            return AsyncCloseError is { } failure ? Task.FromException(failure) : Task.CompletedTask;
        }

        public override void Close()
        {
            if (CloseError is { } failure && !_closeFailedOnce)
            {
                _closeFailedOnce = true;
                throw failure;
            }

            base.Close();
        }

        public override async ValueTask DisposeAsync()
        {
            Disposed = true;
            ReleaseDialectLock();
            await base.DisposeAsync();
            if (DisposeError is not null)
            {
                throw DisposeError;
            }
        }

        protected override void Dispose(bool disposing)
        {
            // The configured close failure is a one-shot provider fault; disposal must not re-throw it.
            _closeFailedOnce = true;
            Disposed = true;
            ReleaseDialectLock();
            base.Dispose(disposing);
        }

        private void ReleaseDialectLock()
        {
            if (ReferenceEquals(dialect.LockConnection, this))
            {
                dialect.ReleaseLock();
            }
        }
    }

    private sealed class MemoryDirectory(TestConnectionFactory factory, ScriptedDialect dialect)
        : ITenantDatabaseTargetDirectory
    {
        private readonly Dictionary<Guid, TenantDatabaseTarget> _targets = new();
        private readonly object _sync = new();

        public DbConnection? LastReadConnection { get; private set; }

        public void Seed(TenantDatabaseTarget target)
        {
            lock (_sync)
            {
                _targets[target.TenantId] = target;
            }
        }

        public void Deactivate(Guid tenantId)
        {
            lock (_sync)
            {
                var current = _targets[tenantId];
                _targets[tenantId] = current with { IsActive = false };
            }
        }

        public Task<TenantDatabaseTarget?> GetTargetAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Find(tenantId));

        public Task<TenantDatabaseTarget?> ReadAsync(DbConnection directoryConnection, Guid tenantId, CancellationToken cancellationToken = default)
        {
            LastReadConnection = directoryConnection;
            return Task.FromResult(Find(tenantId));
        }

        public Task<IReadOnlyList<TenantDatabaseTarget>> GetTargetsAsync(CancellationToken cancellationToken = default)
        {
            lock (_sync)
            {
                return Task.FromResult<IReadOnlyList<TenantDatabaseTarget>>(_targets.Values.ToArray());
            }
        }

        public async Task<string> ReserveAsync(Guid tenantId, string connectionString, CancellationToken cancellationToken = default)
        {
            await using var connection = factory.CreateConnection();
            await connection.OpenAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            await dialect.AcquireDirectoryLockAsync(connection, cancellationToken);
            var key = await dialect.ResolveManagedTargetAsync(connectionString, cancellationToken);
            lock (_sync)
            {
                var conflict = _targets.Values.FirstOrDefault(
                    target => target.TenantId != tenantId && target.Key == key);
                if (conflict is not null)
                {
                    throw new InvalidOperationException(
                        $"Tenant '{tenantId}' shares a database target with tenant '{conflict.TenantId}'.");
                }

                _targets[tenantId] = new TenantDatabaseTarget(tenantId, "tenant", connectionString, key, true);
            }

            await transaction.CommitAsync(cancellationToken);
            return key;
        }

        private TenantDatabaseTarget? Find(Guid tenantId)
        {
            lock (_sync)
            {
                return _targets.TryGetValue(tenantId, out var target) ? target : null;
            }
        }
    }
}