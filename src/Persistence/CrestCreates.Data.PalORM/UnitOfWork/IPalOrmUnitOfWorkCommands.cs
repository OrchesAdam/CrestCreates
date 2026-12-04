using System;
using System.Threading;
using System.Threading.Tasks;

namespace CrestCreates.Data.PalORM.UnitOfWork
{
    /// <summary>
    /// 受限的单位工作命令面：业务只能经参数化 SQL 参与当前受管事务。
    /// 连接、事务与事务控制命令（COMMIT/ROLLBACK/BEGIN/SAVEPOINT/PREPARE TRANSACTION/
    /// SET TRANSACTION 等）永远留在工作单元的所有权边界内——这类语句会被确定性拒绝，
    /// 业务无法提前提交或回滚工作单元的事务。
    /// 无法与 PostgreSQL 词法对齐的字符串形状（E'...' 转义字符串、U&amp;'...' Unicode 转义、
    /// 字符串内反斜杠紧邻歧义引号）同样被拒绝；值一律经插值参数传递。
    /// </summary>
    public interface IPalOrmUnitOfWorkCommands
    {
        /// <summary>在当前受管事务内执行参数化写入/查询语句，返回受影响行数。</summary>
        Task<int> ExecuteAsync(FormattableString commandText, CancellationToken cancellationToken = default);

        /// <summary>在当前受管事务内执行参数化标量查询。</summary>
        Task<T?> ScalarAsync<T>(FormattableString commandText, CancellationToken cancellationToken = default);
    }
}
