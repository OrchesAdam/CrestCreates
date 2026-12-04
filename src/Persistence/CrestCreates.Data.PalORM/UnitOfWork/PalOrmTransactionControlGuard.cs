using System;
using System.Collections.Generic;

namespace CrestCreates.Data.PalORM.UnitOfWork
{
    /// <summary>
    /// 事务控制语句守卫：受限命令面执行前对 SQL 文本做词法扫描，拒绝把 COMMIT/ROLLBACK/
    /// BEGIN/SAVEPOINT/PREPARE TRANSACTION/SET TRANSACTION 等事务控制命令带进受管事务。
    /// 扫描跳过字符串、引用标识符、dollar-quoted 文本与注释（字面量内的关键字不误判），
    /// 多语句文本逐句检查（事务控制只在语句首 token 位置生效）。
    /// 受限面只接受能与 PostgreSQL 词法对齐的 SQL 形状：E'...' 转义字符串、U&'...'/U&"..."
    /// Unicode 转义字面量，以及字符串内「奇数个反斜杠紧邻引号」的歧义形态
    /// （standard_conforming_strings 开关会改变其语句边界语义）一律拒绝，值必须走参数化。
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

                    EnsureNoUnverifiableStringPrefix(commandFormat, start, index);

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

        /// <summary>
        /// 拒绝与 PostgreSQL 词法无法对齐的字符串前缀：E'...'（转义字符串，反斜杠转义引号会
        /// 改变语句边界）与 U&amp;'...'/U&amp;"..."（Unicode 转义字面量，转义符可经 UESCAPE 改写）。
        /// 前缀必须是紧邻的单个字母（E/e 后直接紧跟单引号；U/u 后直接紧跟 &amp; 再紧跟引号）。
        /// </summary>
        private static void EnsureNoUnverifiableStringPrefix(string text, int start, int end)
        {
            if (end - start != 1)
            {
                return;
            }

            var letter = text[start];

            if ((letter == 'E' || letter == 'e') && end < text.Length && text[end] == '\'')
            {
                throw new InvalidOperationException(
                    "Escape string literal (E'...') is not allowed on the restricted PalORM unit-of-work command " +
                    "surface: PostgreSQL applies backslash escape semantics inside escape strings, so the guard " +
                    "cannot align statement boundaries with the server; pass values as parameters.");
            }

            if ((letter == 'U' || letter == 'u') && end + 1 < text.Length && text[end] == '&' &&
                (text[end + 1] == '\'' || text[end + 1] == '"'))
            {
                throw new InvalidOperationException(
                    "Unicode escape literal (U&'...') is not allowed on the restricted PalORM unit-of-work " +
                    "command surface: its backslash escape semantics cannot be verified against the server; " +
                    "pass values as parameters.");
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
            var isString = quote == '\'';
            index++;
            while (index < text.Length)
            {
                if (isString && text[index] == '\\')
                {
                    // 普通字符串里的反斜杠在 standard_conforming_strings=on 时是字面量、off 时是
                    // 转义符：奇数个反斜杠紧邻引号会让两种设置对「引号是否结束字面量」得出不同结论，
                    // 守卫无法与服务端对齐，直接拒绝。偶数个在两种设置下边界一致，放行。
                    var runStart = index;
                    while (index < text.Length && text[index] == '\\')
                    {
                        index++;
                    }

                    if (index < text.Length && text[index] == quote && ((index - runStart) & 1) == 1)
                    {
                        throw new InvalidOperationException(
                            "A string literal containing an odd run of backslashes immediately before a quote is " +
                            "not allowed on the restricted PalORM unit-of-work command surface: " +
                            "standard_conforming_strings changes whether the quote closes the literal, so the guard " +
                            "cannot align statement boundaries with the server; pass values as parameters.");
                    }

                    continue;
                }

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
