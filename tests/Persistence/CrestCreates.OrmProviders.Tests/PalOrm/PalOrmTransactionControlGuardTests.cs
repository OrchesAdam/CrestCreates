using System;
using CrestCreates.Data.PalORM.UnitOfWork;
using FluentAssertions;
using Xunit;

namespace CrestCreates.OrmProviders.Tests.PalOrm;

/// <summary>
/// 受限命令面的事务控制守卫词法矩阵（Issue #197 P2 / G2 R2 修订）：
/// 事务控制命令在多语句、注释、引用片段下都必须被拒绝；普通语句与字面量中的关键字必须放行。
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
    [InlineData("SELECT 1")]
    [InlineData("INSERT INTO t (a) VALUES (1)")]
    [InlineData("UPDATE t SET a = 1 WHERE id = 2")]
    [InlineData("DELETE FROM t WHERE id = 3")]
    [InlineData("WITH x AS (SELECT 1) SELECT * FROM x")]
    [InlineData("SELECT ';COMMIT' AS literal")]
    [InlineData("SELECT E'a;COMMIT' AS literal")]
    [InlineData("SELECT $$;COMMIT$$ AS literal")]
    [InlineData("SELECT $tag$ COMMIT; $tag$ AS literal")]
    [InlineData("SELECT \"COMMIT\" FROM t")]
    [InlineData("SELECT 1 /* ; COMMIT */")]
    [InlineData("DO $$ BEGIN PERFORM 1; END $$")]
    [InlineData("SET LOCAL search_path TO app")]
    [InlineData("SET statement_timeout = 0")]
    [InlineData("PREPARE probe_plan AS SELECT 1")]
    [InlineData("")]
    [InlineData("   ;   ")]
    public void Ordinary_statements_and_quoted_or_commented_literals_pass(string commandFormat)
    {
        var act = () => PalOrmTransactionControlGuard.EnsureNoTransactionControl(commandFormat);

        act.Should().NotThrow("only real transaction control statements may be rejected");
    }
}
