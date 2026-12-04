using System;
using System.Collections.Generic;

namespace CrestCreates.Data.PalORM.UnitOfWork
{
    /// <summary>
    /// 事务控制语句守卫：受限命令面执行前对 SQL 文本做词法扫描，拒绝把 COMMIT/ROLLBACK/
    /// BEGIN/SAVEPOINT/PREPARE TRANSACTION/SET TRANSACTION 等事务控制命令带进受管事务。
    /// 扫描跳过字符串、引用标识符、dollar-quoted 文本与注释（字面量内的关键字不误判），
    /// 多语句文本逐句检查（事务控制只在语句首 token 位置生效）。
    /// 注意：扫描输入是 <see cref="FormattableString.Format"/>（SQL 结构），插值参数已被
    /// 参数化、不参与语句结构，因此不会绕过守卫。
    /// </summary>
    internal static class PalOrmTransactionControlGuard
    {
        private static readonly HashSet<string> BlockedFirstTokens = new(StringComparer.Ordinal)
        {
            "COMMIT",
            "END",
            "ROLLBACK",
            "ABORT",
            "BEGIN",
            "START",
            "SAVEPOINT",
            "RELEASE"
        };

        internal static void EnsureNoTransactionControl(string commandFormat)
        {
            ArgumentNullException.ThrowIfNull(commandFormat);

            var tokens = new string?[2];
            var tokenCount = 0;
            var index = 0;

            while (index < commandFormat.Length)
            {
                var c = commandFormat[index];

                if (char.IsWhiteSpace(c))
                {
                    index++;
                    continue;
                }

                if (c == '-' && index + 1 < commandFormat.Length && commandFormat[index + 1] == '-')
                {
                    index = SkipLineComment(commandFormat, index);
                    continue;
                }

                if (c == '/' && index + 1 < commandFormat.Length && commandFormat[index + 1] == '*')
                {
                    index = SkipBlockComment(commandFormat, index);
                    continue;
                }

                if (c == ';')
                {
                    index++;
                    ThrowIfBlocked(tokens, tokenCount);
                    tokenCount = 0;
                    continue;
                }

                if (c == '\'' || c == '"')
                {
                    index = SkipQuoted(commandFormat, index, c);
                    continue;
                }

                if (c == '$' && TrySkipDollarQuoted(commandFormat, ref index))
                {
                    continue;
                }

                if (char.IsLetter(c) || c == '_')
                {
                    var start = index;
                    while (index < commandFormat.Length &&
                           (char.IsLetterOrDigit(commandFormat[index]) || commandFormat[index] == '_' || commandFormat[index] == '$'))
                    {
                        index++;
                    }

                    if (tokenCount < tokens.Length)
                    {
                        tokens[tokenCount++] = commandFormat.Substring(start, index - start).ToUpperInvariant();
                    }

                    continue;
                }

                index++;
            }

            ThrowIfBlocked(tokens, tokenCount);
        }

        private static void ThrowIfBlocked(string?[] tokens, int tokenCount)
        {
            if (tokenCount == 0)
            {
                return;
            }

            var first = tokens[0]!;
            var second = tokenCount > 1 ? tokens[1] : null;

            var blocked = BlockedFirstTokens.Contains(first) ||
                (first == "PREPARE" && second == "TRANSACTION") ||
                (first == "SET" && (second == "TRANSACTION" || second == "SESSION"));

            if (blocked)
            {
                throw new InvalidOperationException(
                    $"Transaction control statement '{first}{(second is null ? string.Empty : " " + second)}' is not " +
                    "allowed on the restricted PalORM unit-of-work command surface: the connection, the transaction, " +
                    "and transaction control stay inside the unit-of-work ownership boundary.");
            }
        }

        private static int SkipLineComment(string text, int index)
        {
            while (index < text.Length && text[index] != '\n' && text[index] != '\r')
            {
                index++;
            }

            return index;
        }

        private static int SkipBlockComment(string text, int index)
        {
            // PostgreSQL 块注释允许嵌套。
            var depth = 0;
            while (index < text.Length)
            {
                if (text[index] == '/' && index + 1 < text.Length && text[index + 1] == '*')
                {
                    depth++;
                    index += 2;
                    continue;
                }

                if (text[index] == '*' && index + 1 < text.Length && text[index + 1] == '/')
                {
                    depth--;
                    index += 2;
                    if (depth == 0)
                    {
                        return index;
                    }

                    continue;
                }

                index++;
            }

            return index;
        }

        private static int SkipQuoted(string text, int index, char quote)
        {
            index++;
            while (index < text.Length)
            {
                if (text[index] == quote)
                {
                    if (index + 1 < text.Length && text[index + 1] == quote)
                    {
                        index += 2;
                        continue;
                    }

                    return index + 1;
                }

                index++;
            }

            return index;
        }

        private static bool TrySkipDollarQuoted(string text, ref int index)
        {
            // $tag$ ... $tag$（tag 为空或 [A-Za-z_][A-Za-z0-9_]*）；$1 等位参数不是 dollar quote。
            var cursor = index + 1;
            if (cursor < text.Length && text[cursor] != '$' && !char.IsLetter(text[cursor]) && text[cursor] != '_')
            {
                return false;
            }

            while (cursor < text.Length && (char.IsLetterOrDigit(text[cursor]) || text[cursor] == '_'))
            {
                cursor++;
            }

            if (cursor >= text.Length || text[cursor] != '$')
            {
                return false;
            }

            var tag = text.Substring(index, cursor - index + 1);
            var closing = text.IndexOf(tag, cursor + 1, StringComparison.Ordinal);
            index = closing < 0 ? text.Length : closing + tag.Length;
            return true;
        }
    }
}
