using System;
using System.Data.Common;
using CrestCreates.Data.Abstractions;
using PalORM;

namespace CrestCreates.Data.PalORM.UnitOfWork
{
    /// <summary>
    /// PalORM 的原生事务借用边界（P5 D5）：调用方先取得 lease，再经本 borrower 借用当前受管
    /// 窗口的原生事务；只允许在本次调用内使用，不得 Dispose / Commit / Rollback，也不得持有到
    /// scope 之外。lease 失效、Provider 不符、资源实例不符或窗口不活动时确定性拒绝。
    /// </summary>
    public interface IPalOrmTransactionBorrower
    {
        /// <summary>
        /// 校验 lease 并借用当前受管 PalORM 事务；不满足准入时返回 false 且不借出任何句柄。
        /// </summary>
        bool TryBorrow(UnitOfWorkTransactionLease lease, out DbTransaction? transaction);
    }

    internal sealed class PalOrmTransactionBorrower<TProvider> : IPalOrmTransactionBorrower
        where TProvider : IDbProvider
    {
        private readonly PalOrmUnitOfWork<TProvider> _unitOfWork;

        public PalOrmTransactionBorrower(PalOrmUnitOfWork<TProvider> unitOfWork)
        {
            _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
        }

        public bool TryBorrow(UnitOfWorkTransactionLease lease, out DbTransaction? transaction)
        {
            transaction = null;
            ArgumentNullException.ThrowIfNull(lease);
            if (!lease.IsValid || lease.Resource.Provider != OrmProvider.PalORM)
            {
                return false;
            }

            return _unitOfWork.TryBorrowCurrentLeaseOwned(lease.Resource.InstanceId, out transaction);
        }
    }
}
