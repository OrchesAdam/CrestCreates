using System;
using CrestCreates.Data.PalORM.UnitOfWork;
using FluentAssertions;
using Xunit;

namespace CrestCreates.OrmProviders.Tests.PalOrm;

/// <summary>
/// 受限命令面的事务控制守卫词法矩阵（Issue #197 P2 / G2 R2–R3 修订）：
/// 事务控制命令在多语句、注释、引用片段下都必须被拒绝；普通语句与可验证字面量中的关键字必须放行。
/// R3：E'...' 转义字符串、U&amp;... Unicode 转义与「反斜杠紧邻引号」的歧义形态无法与 PostgreSQL
/// 语句边界对齐，一律拒绝（fail-closed）。
/// </summary>
public class PalOrmTransactionControlGuardTests
{
    [Theory]
    [InlineData("COMMIT")]
    [InlineData("  commit ;")]
    [InlineData("END")]
    [InlineData("ROLLBACK")]
    [InlineData("ABORT")]
    [InlineData("BEGIN")]
    [InlineData("START TRANSACTION")]
    [InlineData("SAVEPOINT s1")]
    [InlineData("RELEASE SAVEPOINT s1")]
    [InlineData("PREPARE TRANSACTION 'gid'")]
    [InlineData("SET TRANSACTION READ ONLY")]
    [InlineData("SET SESSION CHARACTERISTICS AS TRANSACTION READ ONLY")]
    [InlineData("SELECT 1; COMMIT")]
    [InlineData("; COMMIT")]
    [InlineData("/* guard */ COMMIT")]
    [InlineData("-- caller note\nCOMMIT")]
    [InlineData("/* nested /* inner */ COMMIT */ COMMIT")]
    public void Transaction_control_statements_are_rejected(string commandFormat)
    {
        var act = () => PalOrmTransactionControlGuard.EnsureNoTransactionControl(commandFormat);

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*transaction control*");
    }

    [Theory]
    // E'...' 转义字符串：反斜杠转义引号会改变 PostgreSQL 的语句边界（R3 探针用例）。
    [InlineData("SELECT E'a;COMMIT' AS literal")]
    [InlineData("SELECT E'\\''; COMMIT")]
    [InlineData("select e'\\'' ; commit")]
    [InlineData("INSERT INTO t (a) VALUES (E'plain')")]
    // U&'...' / U&"..." Unicode 转义字面量。
    [InlineData("SELECT U&'d\\0061t\\+000061'")]
    [InlineData("SELECT u&'d\\0061t'")]
    [InlineData("SELECT U&\"d\\0061t\" FROM t")]
    // 奇数个反斜杠紧邻引号：standard_conforming_strings 决定引号是否结束字面量。
    [InlineData("SELECT 'a\\'' ; COMMIT")]
    [InlineData("SELECT '\\''")]
    [InlineData("SELECT 'a\\\\\\' AS literal")]
    public void Unverifiable_string_shapes_are_rejected(string commandFormat)
    {
        var act = () => PalOrmTransactionControlGuard.EnsureNoTransactionControl(commandFormat);

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*restricted PalORM unit-of-work command surface*");
    }

    [Theory]
    [InlineData("SELECT 1")]
    [InlineData("INSERT INTO t (a) VALUES (1)")]
    [InlineData("UPDATE t SET a = 1 WHERE id = 2")]
    [InlineData("DELETE FROM t WHERE id = 3")]
    [InlineData("WITH x AS (SELECT 1) SELECT * FROM x")]
    [InlineData("SELECT ';COMMIT' AS literal")]
    [InlineData("SELECT 'a''b' AS doubled_quote")]
    [InlineData("SELECT $$;COMMIT$$ AS literal")]
    [InlineData("SELECT $tag$ COMMIT; $tag$ AS literal")]
    [InlineData("SELECT $$ E'\\'' $$ AS literal")]
    [InlineData("SELECT \"COMMIT\" FROM t")]
    [InlineData("SELECT \"E\\\"quoted\" FROM t")]
    [InlineData("SELECT 1 /* ; COMMIT */")]
    [InlineData("DO $$ BEGIN PERFORM 1; END $$")]
    [InlineData("SET LOCAL search_path TO app")]
    [InlineData("SET statement_timeout = 0")]
    [InlineData("PREPARE probe_plan AS SELECT 1")]
    [InlineData("SELECT B'1010' AS bits")]
    [InlineData("SELECT X'1F' AS hex")]
    [InlineData("SELECT 'a\\b' AS literal")]
    [InlineData("SELECT 'a\\\\' AS literal")]
    [InlineData("SELECT e FROM t")]
    [InlineData("SELECT u & 1 FROM t")]
    [InlineData("")]
    [InlineData("   ;   ")]
    public void Ordinary_statements_and_verifiable_literals_pass(string commandFormat)
    {
        var act = () => PalOrmTransactionControlGuard.EnsureNoTransactionControl(commandFormat);

        act.Should().NotThrow("only real transaction control statements and unverifiable string shapes may be rejected");
    }
}
