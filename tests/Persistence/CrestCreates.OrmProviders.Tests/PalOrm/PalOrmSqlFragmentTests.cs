using System;
using CrestCreates.Data.PalORM.Query;
using FluentAssertions;
using Xunit;

namespace CrestCreates.OrmProviders.Tests.PalOrm;

/// <summary>
/// 参数化 SQL 片段契约（Issue #197 P3 / S4）：<see cref="PalOrmSqlFragment.CombineAnd"/>
/// 必须以「每段括号 + 按参数偏移重编号」合并——count/any 与页查询共用同一谓词，
/// 任何一段都不能借 OR 逃出组合条件。
/// </summary>
public class PalOrmSqlFragmentTests
{
    [Fact]
    public void Combining_two_fragments_parenthesizes_each_part_and_reindexes_parameters()
    {
        var first = new PalOrmSqlFragment("\"a\" = {0}", new object?[] { 1 });
        var second = new PalOrmSqlFragment("\"b\" IN ({0}, {1})", new object?[] { 2, 3 });

        PalOrmSqlFragment combined = PalOrmSqlFragment.CombineAnd(new[] { first, second });

        combined.Format.Should().Be("(\"a\" = {0}) AND (\"b\" IN ({1}, {2}))");
        combined.Arguments.Should().Equal(1, 2, 3);
    }

    [Fact]
    public void Combining_wraps_each_fragment_so_an_embedded_or_cannot_escape_the_and_chain()
    {
        var tenant = new PalOrmSqlFragment("\"tenant_id\" = {0}", new object?[] { "t1" });
        var userOr = new PalOrmSqlFragment("\"owner_id\" = {0} OR \"shared\" = TRUE", new object?[] { Guid.Empty });

        PalOrmSqlFragment combined = PalOrmSqlFragment.CombineAnd(new[] { tenant, userOr });

        combined.Format.Should().Be("(\"tenant_id\" = {0}) AND (\"owner_id\" = {1} OR \"shared\" = TRUE)");
        combined.Arguments.Should().Equal("t1", Guid.Empty);
    }

    [Fact]
    public void Escaped_braces_survive_reindexing()
    {
        var first = new PalOrmSqlFragment("\"note\" = {{literal}}", Array.Empty<object?>());
        var second = new PalOrmSqlFragment("\"score\" = {0}", new object?[] { 9 });

        PalOrmSqlFragment combined = PalOrmSqlFragment.CombineAnd(new[] { first, second });

        combined.Format.Should().Be("(\"note\" = {{literal}}) AND (\"score\" = {0})");
        combined.Arguments.Should().Equal(9);
    }

    [Fact]
    public void Combining_nothing_is_always_true_and_a_single_fragment_passes_through()
    {
        PalOrmSqlFragment.CombineAnd(Array.Empty<PalOrmSqlFragment>()).Format.Should().Be("1 = 1");

        var single = new PalOrmSqlFragment("\"score\" > {0}", new object?[] { 5 });
        PalOrmSqlFragment.CombineAnd(new[] { single }).Should().Be(single);
    }

    [Fact]
    public void The_formattable_bridge_exposes_the_frozen_format_and_arguments()
    {
        var fragment = new PalOrmSqlFragment("\"score\" = {0}", new object?[] { 42 });

        FormattableString bridged = fragment.ToFormattableString();

        bridged.Format.Should().Be("\"score\" = {0}");
        bridged.ArgumentCount.Should().Be(1);
        bridged.GetArgument(0).Should().Be(42);
        bridged.GetArguments().Should().Equal(42);
    }
}
