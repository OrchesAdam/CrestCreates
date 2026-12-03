using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Data.Abstractions;
using CrestCreates.Data.Abstractions.UnitOfWorkBase;
using CrestCreates.Domain.DomainEvents;
using CrestCreates.Domain.UnitOfWork;
using PalORM;

namespace CrestCreates.Data.PalORM.UnitOfWork
{
    /// <summary>
    /// PalORM 工作单元：事务生命周期由本单元唯一持有（受管会话由本单元创建并释放），
    /// flush 为 no-op（PalORM 零跟踪、写入立即执行），提交后通知由内核按顺序调用。
    /// </summary>
    /// <remarks>
    /// 结果分类契约与 EF/FreeSql Provider 一致：提交确认即记录；提交派发失败保留句柄交由内核判
    /// Unknown；回滚已确认但释放失败按回滚事实保留（<see cref="UnitOfWorkRollbackCleanupFailureException"/>）；
    /// 回滚无法确认时不以 RolledBack 冒充。会话级重连不被支持（PORM-I03）：连接失效后本单元只报告
    /// 故障，不静默替换连接。
    /// </remarks>
    public sealed class PalOrmUnitOfWork<TProvider> : UnitOfWorkWithEvents,
        IUnitOfWorkAbandonable, IUnitOfWorkCommittedNotifier, IUnitOfWorkManagedResource, IUnitOfWorkDomainEventTracker
        where TProvider : IDbProvider
    {
        private readonly DbOptions _options;
        private readonly List<IHasDomainEvents> _trackedEntities = new();
        private DataSession<TProvider>? _session;
        private DbTransaction? _transaction;
        private bool _disposed;
        private bool _rollbackConfirmedCleanupPending;
        private int _operationInProgress;

        public PalOrmUnitOfWork(DbOptions options, IDomainEventPublisher domainEventPublisher)
            : base(domainEventPublisher)
        {
            _options = options ?? throw new ArgumentNullException(nameof(options));
        }

        /// <summary>当前事务会话（事务开始成功后非 null；生命周期由本单元掌握，业务只读取用）。</summary>
        public DataSession<TProvider>? Session => _session;

        /// <summary>
        /// 开始事务：创建受管会话（打开连接）并开启数据库事务；显式隔离级别按调用方声明原样下发。
        /// 创建失败不留下半开状态，不静默重连。
        /// </summary>
        public override async Task BeginTransactionAsync(UnitOfWorkBeginOptions options, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(options);

            if (_session is not null || _transaction is not null)
            {
                throw new InvalidOperationException("Transaction already in progress");
            }

            EnterOperation("begin");
            try
            {
                var session = await DataSession<TProvider>.CreateAsync(_options, cancellationToken).ConfigureAwait(false);
                try
                {
                    var transaction = await session.BeginTransactionAsync(options.IsolationLevel, cancellationToken)
                        .ConfigureAwait(false);
                    _session = session;
                    _transaction = transaction;
                    _rollbackConfirmedCleanupPending = false;
                }
                catch
                {
                    try
                    {
                        await session.DisposeAsync().ConfigureAwait(false);
                    }
                    catch
                    {
                        // 保留原始开始失败异常；残留会话随作用域释放。
                    }

                    throw;
                }
            }
            finally
            {
                ExitOperation();
            }
        }

        /// <summary>
        /// 数据库提交（不含 flush 与通知）；提交已确认后的会话释放失败作为次级诊断保留。
        /// 提交未确认时保留句柄，交由内核的 abandon/Dispose 终结。
        /// </summary>
        public override async Task CommitTransactionAsync(CancellationToken cancellationToken = default)
        {
            EnterOperation("commit");
            try
            {
                var transaction = _transaction
                    ?? throw new InvalidOperationException("No transaction has been started");

                var committed = false;
                try
                {
                    await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                    committed = true;
                }
                finally
                {
                    if (committed)
                    {
                        _rollbackConfirmedCleanupPending = false;
                        try
                        {
                            await DisposeTransactionAsync().ConfigureAwait(false);
                            await DisposeSessionAsync().ConfigureAwait(false);
                        }
                        catch (Exception cleanupException)
                        {
                            throw new UnitOfWorkCommitCleanupFailureException(
                                "The database commit was confirmed, but releasing the PalORM session failed. " +
                                "The committed fact is preserved; treat this as a cleanup failure, not an unknown commit outcome.",
                                cleanupException);
                        }
                    }
                }
            }
            finally
            {
                ExitOperation();
            }
        }

        /// <summary>
        /// 回滚事务。回滚已确认但释放失败时按回滚事实保留并抛出清理失败；
        /// 回滚未确认时保留句柄，后续 abandon/Dispose 仍可重试终结。
        /// </summary>
        public override async Task RollbackTransactionAsync(CancellationToken cancellationToken = default)
        {
            EnterOperation("rollback");
            try
            {
                if (_transaction is null)
                {
                    _rollbackConfirmedCleanupPending = false;
                    return;
                }

                if (!_rollbackConfirmedCleanupPending)
                {
                    await _transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
                    _rollbackConfirmedCleanupPending = true;
                }

                try
                {
                    await DisposeTransactionAsync().ConfigureAwait(false);
                    await DisposeSessionAsync().ConfigureAwait(false);
                    _rollbackConfirmedCleanupPending = false;
                }
                catch (Exception cleanupException)
                {
                    throw new UnitOfWorkRollbackCleanupFailureException(
                        "The unit of work rollback was confirmed, but releasing the PalORM session failed. " +
                        "The rollback fact is preserved; treat this as a cleanup failure.",
                        cleanupException);
                }
            }
            finally
            {
                ExitOperation();
            }
        }

        /// <summary>
        /// 保存变更（PalORM 立即执行模式：无显式 flush；返回 0 表示成功）。
        /// </summary>
        public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(0);

        /// <summary>
        /// 提交后通知：发布已跟踪实体的域事件；失败不吞掉、不清空未成功发布的事件队列。
        /// </summary>
        public async Task PublishCommittedNotificationsAsync(CancellationToken cancellationToken = default)
        {
            foreach (var entity in new List<IHasDomainEvents>(_trackedEntities))
            {
                foreach (var domainEvent in entity.DomainEvents.ToArray())
                {
                    await _domainEventPublisher.PublishAsync(domainEvent, cancellationToken).ConfigureAwait(false);
                }

                entity.ClearDomainEvents();
                _trackedEntities.Remove(entity);
            }
        }

        /// <inheritdoc />
        public void TrackEntity(IHasDomainEvents entity)
        {
            if (entity.DomainEvents.Count == 0)
            {
                return;
            }

            if (!_trackedEntities.Any(tracked => ReferenceEquals(tracked, entity)))
            {
                _trackedEntities.Add(entity);
            }
        }

        public string? ManagedResourceKind => typeof(DataSession<TProvider>).FullName;

        public string? ManagedResourceConnectionString => _options.ConnectionString;

        public object? ManagedResourceContext => _session;

        public object? ManagedTransactionHandle => _transaction;

        /// <summary>
        /// 未完成退出的终结：**尽力**回滚并释放会话，清空已跟踪实体的域事件队列；
        /// 终结失败不得吞掉——回滚无法确认时抛 <see cref="UnitOfWorkAbandonFailureException"/>，
        /// 回滚已确认但释放失败时抛 <see cref="UnitOfWorkAbandonCleanupFailureException"/>；可重复调用。
        /// </summary>
        public void AbandonPendingWork()
        {
            if (!TryEnterOperation())
            {
                throw new UnitOfWorkAbandonFailureException(
                    "The PalORM unit of work still has an operation in progress; termination cannot be confirmed. " +
                    "The transaction outcome must not be reported as rolled back.",
                    new InvalidOperationException("A commit or rollback is still executing on the same unit of work."));
            }

            try
            {
                Exception? terminationFailure = null;
                var subsequentFailures = new List<Exception>();

                try
                {
                    if (_transaction is not null && !_rollbackConfirmedCleanupPending)
                    {
                        _transaction.Rollback();
                        _rollbackConfirmedCleanupPending = true;
                    }
                }
                catch (Exception exception)
                {
                    // 回滚未确认：保留句柄与所有权，后续 abandon/Dispose 仍可重试终结。
                    terminationFailure = exception;
                }

                if (terminationFailure is null)
                {
                    try
                    {
                        DisposeTransaction();
                        _rollbackConfirmedCleanupPending = false;
                    }
                    catch (Exception exception)
                    {
                        subsequentFailures.Add(exception);
                    }

                    if (subsequentFailures.Count == 0)
                    {
                        try
                        {
                            DisposeSession();
                        }
                        catch (Exception exception)
                        {
                            subsequentFailures.Add(exception);
                        }
                    }
                }

                _trackedEntities.Clear();

                if (terminationFailure is not null)
                {
                    throw new UnitOfWorkAbandonFailureException(
                        "The PalORM unit of work could not confirm the rollback of its pending transaction. " +
                        "The original termination failure is preserved; the transaction outcome must not be reported as rolled back.",
                        terminationFailure,
                        subsequentFailures);
                }

                if (subsequentFailures.Count > 0)
                {
                    throw new UnitOfWorkAbandonCleanupFailureException(
                        "The pending PalORM transaction was rolled back, but releasing the session failed. " +
                        "The rollback fact is preserved; treat this as a cleanup failure.",
                        subsequentFailures);
                }
            }
            finally
            {
                ExitOperation();
            }
        }

        /// <summary>
        /// 释放资源（幂等；尽力终结未完成事务，不覆盖调用方已有结果）。
        /// </summary>
        public override void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;

            if (!TryEnterOperation())
            {
                GC.SuppressFinalize(this);
                return;
            }

            try
            {
                if (_transaction is not null && !_rollbackConfirmedCleanupPending)
                {
                    try
                    {
                        _transaction.Rollback();
                    }
                    catch
                    {
                        // 尽力终结；结果分类不属于 Dispose 的职责。
                    }

                    _rollbackConfirmedCleanupPending = true;
                }

                try
                {
                    DisposeTransaction();
                }
                catch
                {
                    // 尽力释放
                }

                try
                {
                    DisposeSession();
                }
                catch
                {
                    // 尽力释放
                }

                _trackedEntities.Clear();
            }
            finally
            {
                ExitOperation();
                GC.SuppressFinalize(this);
            }
        }

        private async Task DisposeTransactionAsync()
        {
            if (_transaction is null)
            {
                return;
            }

            await _transaction.DisposeAsync().ConfigureAwait(false);
            _transaction = null;
        }

        private void DisposeTransaction()
        {
            if (_transaction is null)
            {
                return;
            }

            _transaction.Dispose();
            _transaction = null;
        }

        private async Task DisposeSessionAsync()
        {
            if (_session is null)
            {
                return;
            }

            await _session.DisposeAsync().ConfigureAwait(false);
            _session = null;
        }

        private void DisposeSession()
        {
            if (_session is null)
            {
                return;
            }

            _session.DisposeAsync().AsTask().GetAwaiter().GetResult();
            _session = null;
        }

        private void EnterOperation(string operation)
        {
            if (Interlocked.CompareExchange(ref _operationInProgress, 1, 0) != 0)
            {
                throw new InvalidOperationException(
                    $"A unit-of-work operation is already in progress; '{operation}' was rejected to keep " +
                    "the native transaction under a single owner.");
            }
        }

        private void ExitOperation() => Interlocked.Exchange(ref _operationInProgress, 0);

        private bool TryEnterOperation() => Interlocked.CompareExchange(ref _operationInProgress, 1, 0) == 0;
    }
}
