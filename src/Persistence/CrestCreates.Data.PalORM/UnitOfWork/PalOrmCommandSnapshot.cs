using System;
using System.Runtime.CompilerServices;

namespace CrestCreates.Data.PalORM.UnitOfWork
{
    /// <summary>
    /// 受限命令面快照：校验**前**唯一一次读取原 <see cref="FormattableString"/> 的
    /// 格式文本、参数个数与各参数，固化为不可变命令；守卫与执行共用同一份快照。
    /// 原对象可能是可变实现（每次读取返回不同文本），若校验读一次、执行再读一次，
    /// 两者看到的语句就可能不同——快照消除该时间差。
    /// </summary>
    internal static class PalOrmCommandSnapshot
    {
        internal static FormattableString Capture(FormattableString commandText)
        {
            var format = commandText.Format;
            var argumentCount = commandText.ArgumentCount;
            var arguments = new object?[argumentCount];
            for (var index = 0; index < argumentCount; index++)
            {
                arguments[index] = commandText.GetArgument(index);
            }

            return FormattableStringFactory.Create(format, arguments);
        }
    }
}
