using System;
using System.Linq;
using System.Linq.Expressions;
using CrestCreates.Data.PalORM.Query;
using FluentAssertions;
using PalORM.PostgreSql;
using Xunit;

namespace CrestCreates.OrmProviders.Tests.PalOrm;

/// <summary>
/// 有界 LINQ 翻译器契约（Issue #197 P3 / S4）：谓词只翻译为参数化 SQL 片段
/// （值绝不拼接文本），子集内的形态产出稳定 SQL，子集外确定性
/// <see cref="NotSupportedException"/>（bounded 契约，无静默回退）。
/// </summary>
public class PalOrmExpressionTranslatorTests
{
    [Fact]
    public void Equality_translates_to_a_parameterized_comparison()
    {
        PalOrmSqlFragment fragment = Translate(e => e.Score == 7);

        fragment.Format.Should().Be("\"score\" = {0}");
        fragment.Arguments.Should().ContainSingle().Which.Should().Be(7);
    }

    [Fact]
    public void An_operand_on_the_left_is_flipped_so_the_entity_property_is_the_column()
    {
        PalOrmSqlFragment fragment = Translate(e => 7 < e.Score);

        fragment.Format.Should().Be("\"score\" > {0}");
        fragment.Arguments.Should().ContainSingle().Which.Should().Be(7);
    }

    [Fact]
    public void Captured_variables_are_evaluated_and_their_values_enter_parameters_only()
    {
        var name = "abc";

        PalOrmSqlFragment fragment = Translate(e => e.Name == name);

        fragment.Format.Should().Be("\"name\" = {0}");
        fragment.Arguments.Should().ContainSingle().Which.Should().Be("abc");
        fragment.Format.Should().NotContain("abc", "values must never be concatenated into SQL text");
    }

    [Fact]
    public void Null_equality_translates_to_is_null_and_is_not_null()
    {
        Translate(e => e.Name == null).Format.Should().Be("\"name\" IS NULL");
        Translate(e => e.Name != null).Format.Should().Be("\"name\" IS NOT NULL");
    }

    [Fact]
    public void A_relational_comparison_with_null_is_rejected()
    {
        int? threshold = null;

        Action act = () => Translate(e => e.Score > threshold);

        act.Should().Throw<NotSupportedException>().WithMessage("*relational comparison with null*");
    }

    [Fact]
    public void And_also_wraps_both_sides_in_parentheses_and_a_bare_bool_property_uses_true()
    {
        PalOrmSqlFragment fragment = Translate(e => e.Score >= 3 && e.IsActive);

        fragment.Format.Should().Be("(\"score\" >= {0}) AND (\"is_active\" = TRUE)");
        fragment.Arguments.Should().ContainSingle().Which.Should().Be(3);
    }

    [Fact]
    public void Or_else_wraps_both_sides_in_parentheses()
    {
        PalOrmSqlFragment fragment = Translate(e => e.Score == 1 || e.Name == "x");

        fragment.Format.Should().Be("(\"score\" = {0}) OR (\"name\" = {1})");
        fragment.Arguments.Should().Equal(1, "x");
    }

    [Fact]
    public void Negation_wraps_the_operand()
    {
        Translate(e => !e.IsActive).Format.Should().Be("NOT (\"is_active\" = TRUE)");
    }

    [Fact]
    public void Contains_translates_a_captured_collection_to_an_in_list_with_parameters()
    {
        var scores = new[] { 4, 5, 6 };

        PalOrmSqlFragment fragment = Translate(e => scores.Contains(e.Score));

        fragment.Format.Should().Be("\"score\" IN ({0}, {1}, {2})");
        fragment.Arguments.Should().Equal(4, 5, 6);
    }

    [Fact]
    public void Contains_over_an_empty_collection_is_always_false()
    {
        var scores = Array.Empty<int>();

        Translate(e => scores.Contains(e.Score)).Format.Should().Be("1 = 0");
    }

    [Fact]
    public void String_equals_translates_to_an_equality_parameterized_by_value()
    {
        PalOrmSqlFragment fragment = Translate(e => string.Equals(e.Name, "x"));

        fragment.Format.Should().Be("\"name\" = {0}");
        fragment.Arguments.Should().ContainSingle().Which.Should().Be("x");
    }

    [Fact]
    public void String_equals_against_null_translates_to_is_null()
    {
        Translate(e => string.Equals(e.Name, null)).Format.Should().Be("\"name\" IS NULL");
    }

    [Fact]
    public void String_equals_with_a_comparison_mode_is_rejected()
    {
        Action act = () => Translate(e => string.Equals(e.Name, "x", StringComparison.Ordinal));

        act.Should().Throw<NotSupportedException>().WithMessage("*StringComparison*");
    }

    [Fact]
    public void Boolean_constants_and_captured_flags_degrade_to_constant_conditions()
    {
        Translate(e => true).Format.Should().Be("1 = 1");

        var onlyActive = true;
        Translate(e => onlyActive).Format.Should().Be("1 = 1");
    }

    [Fact]
    public void Column_to_column_comparisons_are_rejected()
    {
        Action act = () => Translate(e => e.CreationTime == e.CreationTime);

        act.Should().Throw<NotSupportedException>().WithMessage("*column-to-column*");
    }

    [Fact]
    public void Navigation_member_access_is_rejected()
    {
        Action act = () => Translate(e => e.Name.Length == 3);

        act.Should().Throw<NotSupportedException>().WithMessage("*pair an entity property with a value*");
    }

    [Fact]
    public void Method_calls_outside_the_whitelist_are_rejected()
    {
        Action act = () => Translate(e => e.Name.StartsWith("a"));

        act.Should().Throw<NotSupportedException>().WithMessage("*expression node*");
    }

    [Fact]
    public void A_non_evaluable_right_hand_side_is_rejected()
    {
        Action act = () => Translate(e => e.Name == Value());

        act.Should().Throw<NotSupportedException>().WithMessage("*constant or a captured variable*");
    }

    [Fact]
    public void An_entity_without_a_compile_time_registration_is_rejected_with_a_diagnostic()
    {
        Action act = () => PalOrmExpressionTranslator.Translate<UnregisteredEntity, PostgreSqlProvider>(
            e => e.Id == Guid.Empty);

        act.Should().Throw<InvalidOperationException>().WithMessage("*no column mapping*");
    }

    private static PalOrmSqlFragment Translate(Expression<Func<PalQueryProbe, bool>> predicate)
        => PalOrmExpressionTranslator.Translate<PalQueryProbe, PostgreSqlProvider>(predicate);

    private static string Value() => "x";

    private sealed class UnregisteredEntity
    {
        public Guid Id { get; set; }
    }
}
