using System;
using System.Collections.Generic;
using System.Text;

namespace CrestCreates.Data.PalORM.Query;

/// <summary>
/// 参数化 SQL 片段：动态 format 文本（<c>{N}</c> 顺序占位）+ 参数值数组。
/// 值只经 <see cref="FormattableString.GetArgument"/> 进入 PalORM 的 <c>@pN</c> 绑定，
/// 不参与文本拼接。<see cref="CombineAnd"/> 按参数偏移重编号后把多个片段合成一条
/// 「每段加括号」的 AND 条件（供 count/any 与页查询共用同一谓词）。
/// </summary>
internal readonly struct PalOrmSqlFragment
{
    public PalOrmSqlFragment(string format, IReadOnlyList<object?> arguments)
    {
        Format = format;
        Arguments = arguments;
    }

    public string Format { get; }

    public IReadOnlyList<object?> Arguments { get; }

    public bool IsEmpty => Format.Length == 0;

    public static PalOrmSqlFragment AlwaysTrue { get; } = new("1 = 1", Array.Empty<object?>());

    public static PalOrmSqlFragment AlwaysFalse { get; } = new("1 = 0", Array.Empty<object?>());

    public FormattableString ToFormattableString() => new FragmentFormattableString(Format, Arguments);

    /// <summary>把片段以 <c>(…) AND (…)</c> 形式组合；空列表按恒真处理。</summary>
    public static PalOrmSqlFragment CombineAnd(IReadOnlyList<PalOrmSqlFragment> fragments)
    {
        if (fragments.Count == 0)
            return AlwaysTrue;
        if (fragments.Count == 1)
            return fragments[0];

        var format = new StringBuilder();
        var arguments = new List<object?>();
        for (int i = 0; i < fragments.Count; i++)
        {
            if (i > 0)
                format.Append(" AND ");
            format.Append('(');
            AppendReindexed(format, fragments[i], arguments.Count, arguments);
            format.Append(')');
        }

        return new PalOrmSqlFragment(format.ToString(), arguments);
    }

    /// <summary>把本片段接到一段字面前缀之后（前缀可用 <c>{0}..{k-1}</c> 占位自己的参数），
    /// 本片段的占位按前缀参数个数整体后移。</summary>
    public PalOrmSqlFragment Prepend(string prefixFormat, IReadOnlyList<object?> prefixArguments)
    {
        var format = new StringBuilder(prefixFormat);
        var arguments = new List<object?>(prefixArguments);
        AppendReindexed(format, this, prefixArguments.Count, arguments);
        return new PalOrmSqlFragment(format.ToString(), arguments);
    }

    private static void AppendReindexed(
        StringBuilder format, PalOrmSqlFragment fragment, int offset, List<object?> arguments)
    {
        for (int i = 0; i < fragment.Format.Length; i++)
        {
            char current = fragment.Format[i];
            if (current == '{')
            {
                if (i + 1 < fragment.Format.Length && fragment.Format[i + 1] == '{')
                {
                    format.Append("{{");
                    i++;
                    continue;
                }

                int close = fragment.Format.IndexOf('}', i + 1);
                if (close < 0)
                    throw new FormatException("PalORM SQL fragment contains an unclosed '{' placeholder.");
                int index = int.Parse(fragment.Format.AsSpan(i + 1, close - i - 1));
                format.Append('{').Append(index + offset).Append('}');
                i = close;
                continue;
            }

            if (current == '}' && i + 1 < fragment.Format.Length && fragment.Format[i + 1] == '}')
            {
                format.Append("}}");
                i++;
                continue;
            }

            format.Append(current);
        }

        for (int i = 0; i < fragment.Arguments.Count; i++)
            arguments.Add(fragment.Arguments[i]);
    }

    private sealed class FragmentFormattableString : FormattableString
    {
        private readonly string _format;
        private readonly IReadOnlyList<object?> _arguments;

        public FragmentFormattableString(string format, IReadOnlyList<object?> arguments)
        {
            _format = format;
            _arguments = arguments;
        }

        public override string Format => _format;

        public override int ArgumentCount => _arguments.Count;

        public override object? GetArgument(int index) => _arguments[index];

        public override object?[] GetArguments()
        {
            var copy = new object?[_arguments.Count];
            for (int i = 0; i < copy.Length; i++)
                copy[i] = _arguments[i];
            return copy;
        }

        public override string ToString(IFormatProvider? formatProvider)
            => string.Format(formatProvider, _format, GetArguments());
    }
}
