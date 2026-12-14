using CrestCreates.Data.EFCore.UnitOfWork;
using CrestCreates.Data.PalORM.UnitOfWork;
using CrestCreates.Runtime.Delivery.Abstractions.Messages;
using CrestCreates.Runtime.Persistence.PostgreSql;
using EnterpriseManagement.Application.Events;
using EnterpriseManagement.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using PalORM.PostgreSql;

namespace EnterpriseManagement.Web.Integration;

/// <summary>
/// P2.4：按当前受管窗口分派 Outbox 追加的原子组合入口。
/// 活动 PalORM 帧内走 lease + IPalOrmTransactionBorrower 借用原生事务（业务写入与事件追加同事务提交）；
/// 只在 EF 帧内时保持原有 EF borrower 路径（两帧不会同时活动）。
/// </summary>
internal sealed class ErpFrameAwareOutboxAppender(
    IEfCoreTransactionBorrower efBorrower,
    PalOrmUnitOfWork<PostgreSqlProvider> palOrmUnitOfWork,
    IPalOrmTransactionBorrower palOrmBorrower,
    IPostgreSqlOutboxAppender appender) : IErpOutboxAppender
{
    public async ValueTask AppendAsync(OutboxMessage message, CancellationToken cancellationToken)
    {
        if (palOrmUnitOfWork.TryAcquireCurrentLease(out var lease) && lease is { IsValid: true })
        {
            if (!palOrmBorrower.TryBorrow(lease, out var palOrmTransaction)
                || palOrmTransaction is not NpgsqlTransaction palOrmNpgsqlTransaction)
            {
                throw new InvalidOperationException(
                    "PalORM event append requires the active managed PalORM transaction.");
            }

            await appender.AppendAsync(palOrmNpgsqlTransaction, message, cancellationToken);
            return;
        }

        if (efBorrower.TryBorrowCurrent(out var context, out var transaction)
            && context is EnterpriseManagementDbContext
            && transaction?.GetDbTransaction() is NpgsqlTransaction efNpgsqlTransaction)
        {
            await appender.AppendAsync(efNpgsqlTransaction, message, cancellationToken);
            return;
        }

        throw new InvalidOperationException(
            "ERP event append requires an active managed ERP transaction (EF or PalORM).");
    }
}
