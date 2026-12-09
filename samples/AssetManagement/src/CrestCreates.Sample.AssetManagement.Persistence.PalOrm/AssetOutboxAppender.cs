using CrestCreates.Data.Abstractions;
using CrestCreates.Data.PalORM.UnitOfWork;
using CrestCreates.Runtime.Delivery.Abstractions.Messages;
using CrestCreates.Runtime.Delivery.Abstractions.Stores;
using CrestCreates.Runtime.Persistence.PostgreSql;
using Npgsql;

namespace CrestCreates.Sample.AssetManagement.Persistence.PalOrm;

/// <summary>
/// P5 D5: Outbox 共享事务借用（lease 优先）。先取得当前 PalORM 受管事务的受限 lease，
/// 校验 Provider/有效性并经 Provider 专属 borrower 借用原生事务；只能与业务写入在同一
/// 受管窗口内使用，异库/无 lease/过期 lease 一律确定性拒绝。
/// </summary>
public sealed class AssetOutboxAppender
{
    private readonly IUnitOfWorkTransactionLeaseProvider _leaseProvider;
    private readonly IPalOrmTransactionBorrower _borrower;
    private readonly IPostgreSqlOutboxAppender _writer;

    public AssetOutboxAppender(
        IUnitOfWorkTransactionLeaseProvider leaseProvider,
        IPalOrmTransactionBorrower borrower,
        IPostgreSqlOutboxAppender writer)
    {
        _leaseProvider = leaseProvider ?? throw new ArgumentNullException(nameof(leaseProvider));
        _borrower = borrower ?? throw new ArgumentNullException(nameof(borrower));
        _writer = writer ?? throw new ArgumentNullException(nameof(writer));
    }

    public async ValueTask<OutboxAppendResult> AppendAsync(
        OutboxMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);

        if (!_leaseProvider.TryAcquireCurrentLease(out var lease) || lease is null || !lease.IsValid)
        {
            throw new InvalidOperationException(
                "The asset outbox requires an active PalORM unit-of-work transaction in the current managed window.");
        }

        if (lease.Resource.Provider != OrmProvider.PalORM)
        {
            throw new InvalidOperationException(
                "The asset outbox appender is bound to the PalORM provider; a foreign lease was rejected.");
        }

        if (!_borrower.TryBorrow(lease, out var transaction) || transaction is null)
        {
            throw new InvalidOperationException(
                "The active lease could not borrow the managed PalORM transaction.");
        }

        if (transaction is not NpgsqlTransaction npgsqlTransaction)
        {
            throw new InvalidOperationException(
                "The asset outbox appender requires the PostgreSQL provider.");
        }

        return await _writer.AppendAsync(npgsqlTransaction, message, cancellationToken).ConfigureAwait(false);
    }
}
