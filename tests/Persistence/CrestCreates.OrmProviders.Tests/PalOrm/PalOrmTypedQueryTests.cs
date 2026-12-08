using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Data.PalORM.Query;
using CrestCreates.Data.PalORM.Repositories;
using CrestCreates.Data.PalORM.UnitOfWork;
using CrestCreates.Domain.DomainEvents;
using CrestCreates.Domain.Shared.Entities;
using FluentAssertions;
using PalORM;
using PalORM.PostgreSql;
using Xunit;

namespace CrestCreates.OrmProviders.Tests.PalOrm;

/// <summary>
/// PalORM typed 有界查询面契约（Issue #197 P4 / S2）：值优先 seam 直接构造参数化片段
/// （值绝不进入 SQL 文本、不构造表达式树、无闭包求值），运算符/null/空集合/枚举语义
/// 与 <see cref="PalOrmExpressionTranslator"/> 有界子集对齐；非成员选择器与错用算子
/// 确定性拒绝。
/// </summary>
public class PalOrmTypedQueryTests
{
    private static readonly DbOptions Options = new()
    {
        ConnectionString = "Host=127.0.0.1;Port=1;Database=never_connected;Username=probe;Password=probe"
    };

    [Fact]
    public void Selectors_resolve_through_the_palorm_column_mapping()
    {
        Builder.ResolveColumn(e => e.Name).Should().Be("\"name\"");
        Builder.ResolveColumn(e => e.Score).Should().Be("\"score\"");
    }

    [Fact]
    public void Non_member_selectors_are_rejected()
    {
        Action methodCall = () => Builder.ResolveColumn(e => e.Name.Trim());
        Action constant = () => Builder.ResolveColumn(e => "literal");

        methodCall.Should().Throw<NotSupportedException>().WithMessage("*direct member access*");
        constant.Should().Throw<NotSupportedException>().WithMessage("*direct member access*");
    }

    [Theory]
    [InlineData(PalOrmFilterOperator.Equals, " = ")]
    [InlineData(PalOrmFilterOperator.NotEquals, " <> ")]
    [InlineData(PalOrmFilterOperator.GreaterThan, " > ")]
    [InlineData(PalOrmFilterOperator.GreaterThanOrEqual, " >= ")]
    [InlineData(PalOrmFilterOperator.LessThan, " < ")]
    [InlineData(PalOrmFilterOperator.LessThanOrEqual, " <= ")]
    public void Scalar_operators_emit_parameterized_comparisons(PalOrmFilterOperator op, string sqlOperator)
    {
        PalOrmSqlFragment fragment = Builder.BuildScalarFragment("\"score\"", op, 7);

        fragment.Format.Should().Be($"\"score\"{sqlOperator}{{0}}");
        fragment.Arguments.Should().ContainSingle().Which.Should().Be(7);
    }

    [Fact]
    public void Equality_with_null_degrades_to_null_predicates()
    {
        Builder.BuildScalarFragment("\"name\"", PalOrmFilterOperator.Equals, null).Format
            .Should().Be("\"name\" IS NULL");
        Builder.BuildScalarFragment("\"name\"", PalOrmFilterOperator.NotEquals, null).Format
            .Should().Be("\"name\" IS NOT NULL");
    }

    [Theory]
    [InlineData(PalOrmFilterOperator.GreaterThan)]
    [InlineData(PalOrmFilterOperator.GreaterThanOrEqual)]
    [InlineData(PalOrmFilterOperator.LessThan)]
    [InlineData(PalOrmFilterOperator.LessThanOrEqual)]
    public void A_relational_comparison_with_null_is_rejected(PalOrmFilterOperator op)
    {
        Action act = () => Builder.BuildScalarFragment("\"score\"", op, null);

        act.Should().Throw<NotSupportedException>().WithMessage("*relational comparison with null*");
    }

    [Theory]
    [InlineData(PalOrmFilterOperator.Contains, "a!b_c%", "%a!!b!_c!%%")]
    [InlineData(PalOrmFilterOperator.StartsWith, "a!b_c%", "a!!b!_c!%%")]
    [InlineData(PalOrmFilterOperator.EndsWith, "a!b_c%", "%a!!b!_c!%")]
    public void String_matching_emits_like_with_an_escape_clause(
        PalOrmFilterOperator op, string value, string expectedPattern)
    {
        PalOrmSqlFragment fragment = Builder.BuildScalarFragment("\"name\"", op, value);

        fragment.Format.Should().Be("\"name\" LIKE {0} ESCAPE '!'");
        fragment.Arguments.Should().ContainSingle().Which.Should().Be(expectedPattern);
        fragment.Format.Should().NotContain(value, "values must never be concatenated into SQL text");
    }

    [Fact]
    public void String_matching_requires_a_string_value()
    {
        Action act = () => Builder.BuildScalarFragment("\"score\"", PalOrmFilterOperator.Contains, 7);

        act.Should().Throw<ArgumentException>().WithMessage("*requires a string value*");
    }

    [Fact]
    public void Set_filters_emit_parameter_lists()
    {
        PalOrmSqlFragment fragment = Builder.BuildSetFragment(
            "\"score\"", PalOrmFilterOperator.In, new object?[] { 1, 2, 3 });

        fragment.Format.Should().Be("\"score\" IN ({0}, {1}, {2})");
        fragment.Arguments.Should().Equal(1, 2, 3);
    }

    [Fact]
    public void Empty_sets_follow_ef_semantics()
    {
        PalOrmSqlFragment inFragment = Builder.BuildSetFragment(
            "\"score\"", PalOrmFilterOperator.In, Array.Empty<object?>());
        PalOrmSqlFragment notInFragment = Builder.BuildSetFragment(
            "\"score\"", PalOrmFilterOperator.NotIn, Array.Empty<object?>());

        inFragment.Format.Should().Be("1 = 0");
        inFragment.Arguments.Should().BeEmpty();
        notInFragment.Format.Should().Be("1 = 1");
        notInFragment.Arguments.Should().BeEmpty();
    }

    [Fact]
    public void Set_filters_accept_only_in_and_not_in()
    {
        Action act = () => Builder.BuildSetFragment(
            "\"score\"", PalOrmFilterOperator.Equals, new object?[] { 1 });

        act.Should().Throw<ArgumentOutOfRangeException>().WithParameterName("op");
    }

    [Fact]
    public void Null_predicates_emit_is_null_or_is_not_null()
    {
        Builder.BuildNullFragment("\"owner_id\"", true).Format.Should().Be("\"owner_id\" IS NULL");
        Builder.BuildNullFragment("\"owner_id\"", false).Format.Should().Be("\"owner_id\" IS NOT NULL");
    }

    [Fact]
    public void Enum_values_are_normalized_to_their_text_storage()
    {
        PalOrmQueryableBuilder<PalQueryProbe, PostgreSqlProvider>.NormalizeValue(ProbeStatus.Second)
            .Should().Be("Second");
        PalOrmQueryableBuilder<PalQueryProbe, PostgreSqlProvider>.NormalizeValue(7).Should().Be(7);
        PalOrmQueryableBuilder<PalQueryProbe, PostgreSqlProvider>.NormalizeValue(null).Should().BeNull();
    }

    [Fact]
    public void The_repository_exposes_the_typed_source_and_fails_closed_outside_a_unit_of_work()
    {
        typeof(IPalOrmQuerySource<TypedProbeEntity>)
            .IsAssignableFrom(typeof(PalOrmRepository<TypedProbeEntity, Guid, PostgreSqlProvider>))
            .Should().BeTrue();

        using var unitOfWork = new PalOrmUnitOfWork<PostgreSqlProvider>(Options, new NullDomainEventPublisher());
        var repository = new PalOrmRepository<TypedProbeEntity, Guid, PostgreSqlProvider>(unitOfWork);

        Action act = () => repository.CreateTypedQuery();

        act.Should().Throw<InvalidOperationException>().WithMessage("*active PalOrmUnitOfWork*");
    }

    private static class Builder
    {
        public static string ResolveColumn<TKey>(System.Linq.Expressions.Expression<Func<PalQueryProbe, TKey>> selector)
            => PalOrmQueryableBuilder<PalQueryProbe, PostgreSqlProvider>.ResolveColumn(selector);

        public static PalOrmSqlFragment BuildScalarFragment(string column, PalOrmFilterOperator op, object? value)
            => PalOrmQueryableBuilder<PalQueryProbe, PostgreSqlProvider>.BuildScalarFragment(column, op, value);

        public static PalOrmSqlFragment BuildSetFragment(
            string column, PalOrmFilterOperator op, IReadOnlyList<object?> values)
            => PalOrmQueryableBuilder<PalQueryProbe, PostgreSqlProvider>.BuildSetFragment(column, op, values);

        public static PalOrmSqlFragment BuildNullFragment(string column, bool isNull)
            => PalOrmQueryableBuilder<PalQueryProbe, PostgreSqlProvider>.BuildNullFragment(column, isNull);
    }

    private sealed class NullDomainEventPublisher : IDomainEventPublisher
    {
        public Task PublishAsync(IDomainEvent domainEvent, CancellationToken cancellationToken = default)
            => Task.CompletedTask;

        public Task PublishAsync<TEvent>(TEvent domainEvent, CancellationToken cancellationToken = default)
            where TEvent : IDomainEvent
            => Task.CompletedTask;
    }
}

public enum ProbeStatus
{
    First,
    Second,
}

[Table("pal_typed_probe")]
public class TypedProbeEntity : IEntity<Guid>
{
    [Key(AutoIncrement = false)]
    [Column("id")]
    public Guid Id { get; set; }

    [Column("name")]
    public string Name { get; set; } = string.Empty;
}
