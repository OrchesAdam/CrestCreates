using System;
using System.Collections.Generic;
using System.Data;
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
    /// PalORM 工作单元：事务生命周期由本单元唯一持有——连接由本单元创建并打开，
    /// 会话是 <see cref="DataSession{TProvider}.AttachManaged"/> 的受管借入视图（P1 seam），
    /// 无自治事务/重连/并行读/会话级 SQL 降级路径；flush 为事务内探针（PalORM 零跟踪、写入立即执行），
    /// 提交后通知由内核按顺序调用。
    /// </summary>
    /// <remarks>
    /// 结果分类契约与 EF/FreeSql Provider 一致：提交确认即记录；提交派发失败保留句柄交由内核判
    /// Unknown；回滚已确认但释放失败按回滚事实保留（<see cref="UnitOfWorkRollbackCleanupFailureException"/>）；
    /// 回滚无法确认时不以 RolledBack 冒充。连接失效后本单元只报告故障，不静默替换连接（PORM-I03）。
    /// </remarks>
    public sealed class PalOrmUnitOfWork<TProvider> : UnitOfWorkWithEvents,
        IUnitOfWorkAbandonable, IUnitOfWorkCommittedNotifier, IUnitOfWorkManagedResource,
        IUnitOfWorkDomainEventTracker, IPalOrmUnitOfWorkCommands, IUnitOfWorkTransactionLeaseProvider
        where TProvider : IDbProvider
    {
        private readonly DbOptions _options;
        private readonly List<IHasDomainEvents> _trackedEntities = new();
        private readonly object _resourceIdentity = new();
        private readonly Guid _leaseResourceId = Guid.NewGuid();
        private object? _transactionIdentity;
        private Guid _transactionLeaseId = Guid.NewGuid();
        private UnitOfWorkExecutionTokenSource? _ownerFrameSource;
        private DbConnection? _connection;
        private DataSession<TProvider>? _session;
        private DbTransaction? _transaction;
        private int _disposed;
        private int _disposeRequested;
        private bool _rollbackConfirmedCleanupPending;
        private int _operationInProgress;

        public PalOrmUnitOfWork(DbOptions options, IDomainEventPublisher domainEventPublisher)
            : base(domainEventPublisher)
        {
            _options = options ?? throw new ArgumentNullException(nameof(options));
        }

        /// <summary>当前受管会话（事务开始成功后非 null；连接/事务对象不出 UoW 所有权边界，
        /// 业务只能经 <see cref="IPalOrmUnitOfWorkCommands"/> 的受限命令面参与事务）。</summary>
        internal DataSession<TProvider>? Session => _session;

        /// <summary>
        /// 开始事务：本单元创建并打开连接（不经普通会话的隐式重连路径），在其上开启数据库事务，
        /// 再以 <see cref="DataSession{TProvider}.AttachManaged"/> 借入受管视图——借入后会话的
        /// 重绑/自治事务/并行读/会话级 SQL 全部被 P1 守卫拒绝，断线不会换新后端自动提交。
        /// 创建失败按 会话 → 事务 → 连接 的顺序释放，不留下半开状态。
        /// </summary>
        public override async Task BeginTransactionAsync(UnitOfWorkBeginOptions options, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(options);

            EnterOperation("begin");
            try
            {
                EnsureOwnerFrameMayBegin();

                if (_connection is not null || _session is not null || _transaction is not null)
                {
                    throw new InvalidOperationException("Transaction already in progress");
                }

                DbConnection connection = TProvider.CreateConnection(_options.ResolveConnectionString(), _options);
                DbTransaction? transaction = null;
                DataSession<TProvider>? session = null;
                CancellationTokenSource? openScope = null;
                try
                {
                    try
                    {
                        openScope = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                        Task openTask = connection.OpenAsync(openScope.Token);
                        if (!openTask.IsCompleted)
                        {
                            openScope.CancelAfter(_options.ConnectionTimeout);
                        }

                        await openTask.ConfigureAwait(false);

                        // Open 同步完成时上面的 CancelAfter 从未武装；重新武装以覆盖随后的
                        // Provider 初始化，保持与 DataSession.CreateAsync 相同的可取消边界。
                        openScope.CancelAfter(_options.ConnectionTimeout);
                        await TProvider.InitializeConnectionAsync(connection, openScope.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException timeoutException) when (!cancellationToken.IsCancellationRequested)
                    {
                        // 连接打开/初始化超时：与 DataSession.CreateAsync 一致包装为 TimeoutException，
                        // 调用方取消（isCancellationRequested）不被改写，原样传播。
                        throw new TimeoutException(
                            $"Connection open timed out after {_options.ConnectionTimeout}.",
                            timeoutException);
                    }

                    transaction = options.IsolationLevel is { } isolationLevel
                        ? await connection.BeginTransactionAsync(isolationLevel, cancellationToken).ConfigureAwait(false)
                        : await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
                    // 用事务的归属连接建立借入视图（AttachManaged 校验事务归属该连接）；
                    // 对普通 Provider 与本单元创建的连接是同一实例。
                    DbConnection sessionConnection = transaction.Connection
                        ?? throw new InvalidOperationException(
                            "The freshly started transaction is not associated with the created connection.");
                    session = DataSession<TProvider>.AttachManaged(sessionConnection, transaction, _options);
                }
                catch
                {
                    if (session is not null)
                    {
                        try
                        {
                            await session.DisposeAsync().ConfigureAwait(false);
                        }
                        catch
                        {
                            // 保留原始开始失败异常。
                        }
                    }

                    if (transaction is not null)
                    {
                        try
                        {
                            await transaction.DisposeAsync().ConfigureAwait(false);
                        }
                        catch
                        {
                            // 保留原始开始失败异常。
                        }
                    }

                    try
                    {
                        await connection.DisposeAsync().ConfigureAwait(false);
                    }
                    catch
                    {
                        // 保留原始开始失败异常。
                    }

                    throw;
                }
                finally
                {
                    openScope?.Dispose();
                }

                _connection = connection;
                _transaction = transaction;
                _transactionIdentity = new object();
                _transactionLeaseId = Guid.NewGuid();
                _session = session;
                _rollbackConfirmedCleanupPending = false;
                // 捕获发起 Begin 的受管帧：显式结算只允许该帧（join 参与者帧 IsOwner=false 不得结算）。
                _ownerFrameSource = UnitOfWorkExecutionContext.TryGetCurrentFrameSource(out var frameSource)
                    ? frameSource
                    : null;
            }
            finally
            {
                ExitOperation();
            }

            // 释放请求与 begin 并发：协调回收已在 ExitOperation 完成，本调用不得再暴露半会话。
            if (Volatile.Read(ref _disposed) != 0)
            {
                throw new ObjectDisposedException(nameof(PalOrmUnitOfWork<TProvider>));
            }
        }

        /// <summary>
        /// 数据库提交（不含 flush 与通知）；提交已确认后的资源释放失败作为次级诊断保留。
        /// 提交未确认时保留句柄，交由内核的 abandon/Dispose 终结。
        /// </summary>
        public override async Task CommitTransactionAsync(CancellationToken cancellationToken = default)
        {
            EnterOperation("commit");
            try
            {
                var transaction = _transaction
                    ?? throw new InvalidOperationException("No transaction has been started");

                EnsureOwnerSettlement("commit");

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
                            await DisposeSessionAsync().ConfigureAwait(false);
                            await DisposeTransactionAsync().ConfigureAwait(false);
                            await DisposeConnectionAsync().ConfigureAwait(false);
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

                EnsureOwnerSettlement("rollback");

                if (!_rollbackConfirmedCleanupPending)
                {
                    await _transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
                    _rollbackConfirmedCleanupPending = true;
                }

                try
                {
                    await DisposeSessionAsync().ConfigureAwait(false);
                    await DisposeTransactionAsync().ConfigureAwait(false);
                    await DisposeConnectionAsync().ConfigureAwait(false);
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
        /// 保存变更（PalORM 立即执行模式：无显式 flush）。该阶段执行事务内探针，
        /// 作为提交前的结算自检——PostgreSQL 在任何语句错误后会把事务标记为 aborted，
        /// 此后的 COMMIT 被服务端当作 ROLLBACK 执行且驱动不抛异常；探针失败使 flush 阶段
        /// 捕获该状态，由内核按「已确认回滚」分类（Failed/RolledBack、零通知），
        /// 而不是把丢弃的事务报告成已提交。返回 0 表示 flush 成功。
        /// </summary>
        public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            var session = _session;
            if (session is not null)
            {
                await session.ScalarAsync<int>($"SELECT 1", ct: cancellationToken).ConfigureAwait(false);
            }

            return 0;
        }

        /// <summary>
        /// 受限命令面写入：参数化 SQL 在当前受管事务内执行；事务控制语句被确定性拒绝，
        /// 连接/事务对象不出本单元的所有权边界。命令文本与参数在校验前固化为快照，
        /// 校验与执行共用同一份快照（可变的 <see cref="FormattableString"/> 实现无法在两次读取间换文本）。
        /// </summary>
        public async Task<int> ExecuteAsync(FormattableString commandText, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(commandText);

            EnterOperation("execute");
            try
            {
                var session = RequireCommandSession();
                var command = PalOrmCommandSnapshot.Capture(commandText);
                PalOrmTransactionControlGuard.EnsureNoTransactionControl(command.Format);
                return await session.ExecuteAsync(command, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                ExitOperation();
            }
        }

        /// <summary>
        /// 受限命令面标量查询：参数化 SQL 在当前受管事务内执行；事务控制语句被确定性拒绝。
        /// 与 <see cref="ExecuteAsync"/> 同一快照语义：校验与执行共用同一份固化命令。
        /// </summary>
        public async Task<T?> ScalarAsync<T>(FormattableString commandText, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(commandText);

            EnterOperation("scalar");
            try
            {
                var session = RequireCommandSession();
                var command = PalOrmCommandSnapshot.Capture(commandText);
                PalOrmTransactionControlGuard.EnsureNoTransactionControl(command.Format);
                return await session.ScalarAsync<T>(command, ct: cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                ExitOperation();
            }
        }

        private DataSession<TProvider> RequireCommandSession()
            => _session
                ?? throw new InvalidOperationException(
                    "The PalORM unit of work has no active managed transaction; commands require a started unit of work.");

        /// <summary>
        /// CAP 参与入口（P5 D5）：仅为「当前受管窗口 + 本 owner 帧 + 活动事务」签发受限借用 lease。
        /// 无活动事务、非 owner 帧、终态/已释放一律拒绝；lease 的 live 有效性绑定本事务关联与
        /// owner 生命周期。公开 lease 不携带任何生命周期或原生命柄。
        /// </summary>
        public bool TryAcquireCurrentLease(out UnitOfWorkTransactionLease? lease)
        {
            lease = null;
            var transaction = _transaction;
            if (transaction is null || _session is null)
            {
                return false;
            }

            if (_ownerFrameSource is not { } owner
                || !UnitOfWorkExecutionContext.TryGetCurrentFrameSource(out var currentFrame)
                || !ReferenceEquals(currentFrame, owner)
                || owner.State != UnitOfWorkState.Active
                || owner.IsReleased)
            {
                return false;
            }

            // G5-R2-N01：死原生事务（对象终结/连接不可操作）不签发 lease——返回 false 且
            // lease 为 null，而不是交出一个 IsValid=false 的新 lease。
            if (!IsNativeTransactionUsable(transaction))
            {
                return false;
            }

            var resource = new UnitOfWorkResourceIdentity(
                OrmProvider.PalORM,
                typeof(DataSession<TProvider>).FullName ?? typeof(DataSession<TProvider>).Name,
                _leaseResourceId);
            lease = new UnitOfWorkTransactionLease(
                resource,
                new PalOrmTransactionIdentity(this, transaction, owner, _transactionLeaseId));
            return true;
        }

        private static bool IsNativeTransactionUsable(DbTransaction transaction)
        {
            try
            {
                return transaction.Connection is { State: ConnectionState.Open };
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>
        /// Provider 专属借用准入：lease 的资源实例必须是本单元，且当前仍满足 lease 签发条件；
        /// 原生事务只在本次调用内借出，不转移所有权。
        /// </summary>
        internal bool TryBorrowCurrentLeaseOwned(Guid resourceInstanceId, out DbTransaction? transaction)
        {
            transaction = null;
            if (resourceInstanceId != _leaseResourceId)
            {
                return false;
            }

            if (!TryAcquireCurrentLease(out var lease) || lease is null || !lease.IsValid)
            {
                return false;
            }

            transaction = _transaction;
            return transaction is not null;
        }

        private sealed class PalOrmTransactionIdentity : IUnitOfWorkTransactionIdentity
        {
            private readonly PalOrmUnitOfWork<TProvider> _owner;
            private readonly DbTransaction _transaction;
            private readonly UnitOfWorkExecutionTokenSource _ownerSource;
            private UnitOfWorkNativeTransactionMarker? _marker;

            public PalOrmTransactionIdentity(
                PalOrmUnitOfWork<TProvider> owner,
                DbTransaction transaction,
                UnitOfWorkExecutionTokenSource ownerSource,
                Guid transactionId)
            {
                _owner = owner;
                _transaction = transaction;
                _ownerSource = ownerSource;
                TransactionId = transactionId;
            }

            public Guid TransactionId { get; }

            public bool IsCompleted
                => _ownerSource.State != UnitOfWorkState.Active
                   || _ownerSource.IsReleased
                   || !ReferenceEquals(_owner._transaction, _transaction)
                   // 复用 PalORM 受管会话的活性事实（Connection 位失 = 事务对象终结），并进一步
                   // 要求连接处于可操作状态：连接已断开/破裂时事务同样不得再参与组合。
                   || !IsNativeTransactionUsable(_transaction);

            public IsolationLevel? IsolationLevel
            {
                get
                {
                    try
                    {
                        return _transaction.IsolationLevel;
                    }
                    catch (Exception)
                    {
                        return null;
                    }
                }
            }

            public object NativeTransaction => _marker ??= new UnitOfWorkNativeTransactionMarker(TransactionId);
        }

        /// <summary>
        /// 开始准入：参与者帧（IsOwner=false）内不得在共享实例上开新事务。
        /// 参与者可经公开终结路径（Abandon/Dispose，登记边界）丢弃 owner 事务；若允许其随后 Begin，
        /// 共享实例会被参与者帧重新占用并可合法提交。无可见帧（单元直连）保持既有语义。
        /// </summary>
        private static void EnsureOwnerFrameMayBegin()
        {
            if (UnitOfWorkExecutionContext.TryGetCurrentFrameSource(out var frameSource) &&
                frameSource is { IsOwner: false })
            {
                throw new InvalidOperationException(
                    "A joined participant must not start a transaction on the shared PalORM unit of work. " +
                    "Only the owner frame may begin; participants join the owner's transaction instead.");
            }
        }

        /// <summary>
        /// 结算 owner 准入：显式结算（commit/rollback）只允许发起 Begin 的受管帧调用。
        /// join 参与者经 <see cref="IUnitOfWorkScope.UnitOfWork"/> 拿到同一 Provider 实例，
        /// 但参与者帧（IsOwner=false）不是所有者——直接结算会绕过内核结算提前提交 owner 的事务。
        /// Begin 时无受管帧（单元直连）且结算时仍无帧时保持既有语义。
        /// </summary>
        private void EnsureOwnerSettlement(string operation)
        {
            var frameVisible = UnitOfWorkExecutionContext.TryGetCurrentFrameSource(out var currentFrame);
            if (_ownerFrameSource is null)
            {
                if (!frameVisible)
                {
                    return;
                }
            }
            else if (frameVisible && ReferenceEquals(currentFrame, _ownerFrameSource))
            {
                return;
            }

            throw new InvalidOperationException(
                $"Only the unit-of-work owner frame may {operation} the PalORM transaction. " +
                "A joined participant shares the provider instance but must not settle the owner's transaction; " +
                "participant completion is recorded by the owner's unit-of-work scope.");
        }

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

        /// <summary>逻辑资源身份（仅引用关联；不暴露可操作的会话/连接/事务对象）。</summary>
        public object? ManagedResourceContext => _session is null ? null : _resourceIdentity;

        /// <summary>事务身份：不透明引用标记，每个事务实例唯一；原生事务对象不出受控内部边界。</summary>
        public object? ManagedTransactionHandle => _transaction is null ? null : _transactionIdentity;

        /// <summary>
        /// 原生事务句柄：仅供受控内部集成路径（内核 lease/borrower 接线、故障夹具）。
        /// 公开面（<see cref="IUnitOfWorkManagedResource"/> 与内核准入）只消费不透明身份；
        /// 业务侧一律经 <see cref="IPalOrmUnitOfWorkCommands"/> 参与受管事务。
        /// </summary>
        internal DbTransaction? NativeTransaction => _transaction;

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
                        DisposeSession();
                    }
                    catch (Exception exception)
                    {
                        subsequentFailures.Add(exception);
                    }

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
                            DisposeConnection();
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
        /// 释放请求与进行中的操作协调：拿不到操作所有权时保留可重试状态，由操作的退出路径
        /// （<see cref="ExitOperation"/>）完成回收，保证连接最终被释放而不是静默遗留。
        /// </summary>
        public override void Dispose()
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                GC.SuppressFinalize(this);
                return;
            }

            Interlocked.Exchange(ref _disposeRequested, 1);

            if (!TryEnterOperation())
            {
                // 操作进行中：释放请求已登记，ExitOperation 在其完成时协调回收；
                // 本对象不置 _disposed，保留可重试状态（再次 Dispose 或退出路径均可完成）。
                return;
            }

            try
            {
                CleanupForDispose();
                Interlocked.Exchange(ref _disposed, 1);
            }
            finally
            {
                Interlocked.Exchange(ref _operationInProgress, 0);
            }

            GC.SuppressFinalize(this);
        }

        private void CleanupForDispose()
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
                DisposeSession();
            }
            catch
            {
                // 尽力释放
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
                DisposeConnection();
            }
            catch
            {
                // 尽力释放
            }

            _trackedEntities.Clear();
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

        private async Task DisposeTransactionAsync()
        {
            if (_transaction is null)
            {
                return;
            }

            await _transaction.DisposeAsync().ConfigureAwait(false);
            _transaction = null;
            _transactionIdentity = null;
            _ownerFrameSource = null;
        }

        private void DisposeTransaction()
        {
            if (_transaction is null)
            {
                return;
            }

            _transaction.Dispose();
            _transaction = null;
            _transactionIdentity = null;
            _ownerFrameSource = null;
        }

        private async Task DisposeConnectionAsync()
        {
            if (_connection is null)
            {
                return;
            }

            await _connection.DisposeAsync().ConfigureAwait(false);
            _connection = null;
        }

        private void DisposeConnection()
        {
            if (_connection is null)
            {
                return;
            }

            _connection.DisposeAsync().AsTask().GetAwaiter().GetResult();
            _connection = null;
        }

        private void EnterOperation(string operation)
        {
            if (Volatile.Read(ref _disposeRequested) != 0)
            {
                throw new ObjectDisposedException(nameof(PalOrmUnitOfWork<TProvider>));
            }

            if (Interlocked.CompareExchange(ref _operationInProgress, 1, 0) != 0)
            {
                throw new InvalidOperationException(
                    $"A unit-of-work operation is already in progress; '{operation}' was rejected to keep " +
                    "the native transaction under a single owner.");
            }

            if (Volatile.Read(ref _disposeRequested) != 0)
            {
                ExitOperation();
                throw new ObjectDisposedException(nameof(PalOrmUnitOfWork<TProvider>));
            }
        }

        private void ExitOperation()
        {
            Interlocked.Exchange(ref _operationInProgress, 0);

            if (Volatile.Read(ref _disposeRequested) == 0 || Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            if (!TryEnterOperation())
            {
                // 另一操作已接管所有权；其退出时再次协调。
                return;
            }

            try
            {
                CleanupForDispose();
                Interlocked.Exchange(ref _disposed, 1);
            }
            finally
            {
                Interlocked.Exchange(ref _operationInProgress, 0);
            }

            GC.SuppressFinalize(this);
        }

        private bool TryEnterOperation() => Interlocked.CompareExchange(ref _operationInProgress, 1, 0) == 0;
    }
}
