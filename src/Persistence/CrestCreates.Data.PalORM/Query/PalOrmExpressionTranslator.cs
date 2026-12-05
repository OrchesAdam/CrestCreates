using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Text;
using PalORM;

namespace CrestCreates.Data.PalORM.Query;

/// <summary>
/// 有界表达式翻译器：把 LINQ 谓词表达式翻译为 PalORM 的
/// <see cref="FormattableString"/> 参数化条件（值只进 <c>@pN</c> 占位，绝不拼接文本）。
/// <para>支持子集：<c>==</c>/<c>!=</c>/<c>&gt;</c>/<c>&gt;=</c>/<c>&lt;</c>/<c>&lt;=</c>、
/// <c>&amp;&amp;</c>/<c>||</c>/<c>!</c>、实体属性与 <c>null</c> 比较、<c>list.Contains(e.Prop)</c>、
/// <c>string.Equals</c>、布尔属性直判、捕获变量/闭包常量求值、隐式 <see cref="ExpressionType.Convert"/>
/// 提升。其余形态（方法调用白名单外、导航属性、算术、子查询、列与列比较）确定性
/// <see cref="NotSupportedException"/>（bounded 契约）。</para>
/// <para>闭包求值走反射（<see cref="FieldInfo"/> / <see cref="PropertyInfo"/>），
/// <b>JIT-verified only、NativeAOT 未验证</b>（P3 支持级别；退出路径见 P3 计划 D5）。</para>
/// </summary>
internal static class PalOrmExpressionTranslator
{
    private const string UnsupportedPrefix =
        "PalORM repositories only support a bounded predicate subset "
        + "(comparisons, &&/||/!, null checks, list.Contains, string.Equals). Unsupported: ";

    /// <summary>翻译实体谓词；列名经 <typeparamref name="TProvider"/> 的方言引用符引用。</summary>
    public static PalOrmSqlFragment Translate<TEntity, TProvider>(Expression<Func<TEntity, bool>> predicate)
        where TEntity : class
        where TProvider : IDbProvider
    {
        ArgumentNullException.ThrowIfNull(predicate);
        if (predicate.Parameters.Count != 1)
            throw new NotSupportedException(
                $"PalORM repositories only translate single-parameter predicates. Unsupported: predicate with {predicate.Parameters.Count} parameters.");

        var columns = ResolveColumns<TEntity, TProvider>();
        var builder = new SqlFragmentBuilder();
        AppendPredicate(predicate.Body, predicate.Parameters[0], columns, builder);

        return builder.Build();
    }

    /// <summary>属性名 → 方言引用后的列名（供数据权限等 builder 形状谓词复用）。</summary>
    public static string ResolveColumn<TEntity, TProvider>(string propertyName)
        where TEntity : class
        where TProvider : IDbProvider
    {
        if (!PalORM_Runtime.PropertyToColumn.TryGetValue(typeof(TEntity), out var columns))
            throw new InvalidOperationException(
                $"PalORM entity '{typeof(TEntity).FullName}' has no column mapping; declare it with [Table]/[Column] "
                + "and reference CrestCreates.PalORM.SourceGen so the compile-time registration runs.");
        if (!columns.TryGetValue(propertyName, out string? column))
            throw new NotSupportedException(
                $"Property '{propertyName}' is not mapped for PalORM entity '{typeof(TEntity).Name}'.");
        return TProvider.QuoteIdentifier(column);
    }

    private static IReadOnlyDictionary<string, string> ResolveColumns<TEntity, TProvider>()
        where TEntity : class
        where TProvider : IDbProvider
    {
        if (!PalORM_Runtime.PropertyToColumn.TryGetValue(typeof(TEntity), out var columns))
            throw new InvalidOperationException(
                $"PalORM entity '{typeof(TEntity).FullName}' has no column mapping; declare it with [Table]/[Column] "
                + "and reference CrestCreates.PalORM.SourceGen so the compile-time registration runs.");

        var quoted = new Dictionary<string, string>(columns.Count, StringComparer.Ordinal);
        foreach (KeyValuePair<string, string> column in columns)
            quoted[column.Key] = TProvider.QuoteIdentifier(column.Value);
        return quoted;
    }

    private static void AppendPredicate(
        Expression expression,
        ParameterExpression parameter,
        IReadOnlyDictionary<string, string> columns,
        SqlFragmentBuilder builder)
    {
        expression = StripConvert(expression);

        switch (expression)
        {
            case BinaryExpression binary when binary.NodeType is
                ExpressionType.Equal or ExpressionType.NotEqual or
                ExpressionType.GreaterThan or ExpressionType.GreaterThanOrEqual or
                ExpressionType.LessThan or ExpressionType.LessThanOrEqual:
                AppendComparison(binary, parameter, columns, builder);
                return;

            case BinaryExpression binary when binary.NodeType is ExpressionType.AndAlso:
                AppendWrapped(binary.Left, parameter, columns, builder);
                builder.AppendLiteral(" AND ");
                AppendWrapped(binary.Right, parameter, columns, builder);
                return;

            case BinaryExpression binary when binary.NodeType is ExpressionType.OrElse:
                AppendWrapped(binary.Left, parameter, columns, builder);
                builder.AppendLiteral(" OR ");
                AppendWrapped(binary.Right, parameter, columns, builder);
                return;

            case UnaryExpression unary when unary.NodeType is ExpressionType.Not:
                builder.AppendLiteral("NOT ");
                AppendWrapped(unary.Operand, parameter, columns, builder);
                return;

            case MemberExpression member when member.Expression == parameter && member.Type == typeof(bool):
                builder.AppendLiteral(Column(columns, member.Member.Name));
                builder.AppendLiteral(" = TRUE");
                return;

            case MethodCallExpression call when IsContains(call):
                AppendContains(call, parameter, columns, builder);
                return;

            case MethodCallExpression call when IsStringEquals(call):
                AppendStringEquals(call, parameter, columns, builder);
                return;

            case MethodCallExpression call when IsInstanceEquals(call):
                AppendInstanceEquals(call, parameter, columns, builder);
                return;

            case ConstantExpression constant when constant.Type == typeof(bool):
                builder.AppendLiteral((bool)constant.Value! ? "1 = 1" : "1 = 0");
                return;

            case MemberExpression when !ReferencesParameter(expression, parameter):
                // 闭包布尔常量（如 e => onlyActive）
                bool value = EvaluateBooleanConstant(expression);
                builder.AppendLiteral(value ? "1 = 1" : "1 = 0");
                return;

            default:
                throw new NotSupportedException(
                    $"{UnsupportedPrefix}expression node '{expression.NodeType}' ({expression.Type.Name}).");
        }
    }

    private static void AppendWrapped(
        Expression expression,
        ParameterExpression parameter,
        IReadOnlyDictionary<string, string> columns,
        SqlFragmentBuilder builder)
    {
        builder.AppendLiteral("(");
        AppendPredicate(expression, parameter, columns, builder);
        builder.AppendLiteral(")");
    }

    private static void AppendComparison(
        BinaryExpression binary,
        ParameterExpression parameter,
        IReadOnlyDictionary<string, string> columns,
        SqlFragmentBuilder builder)
    {
        Expression left = StripConvert(binary.Left);
        Expression right = StripConvert(binary.Right);

        bool leftIsMember = IsEntityMember(left, parameter);
        bool rightIsMember = IsEntityMember(right, parameter);
        if (leftIsMember == rightIsMember)
            throw new NotSupportedException(
                $"{UnsupportedPrefix}comparisons must pair an entity property with a value "
                + "(column-to-column comparisons are outside the bounded subset).");

        if (!leftIsMember)
        {
            (left, right) = (right, left);
            binary = Flip(binary);
        }

        var member = (MemberExpression)left;
        string column = Column(columns, member.Member.Name);

        // null 比较 → IS [NOT] NULL（仅等值；关系比较带 null 不翻译）
        bool evaluable = TryEvaluate(right, out object? value);
        if (evaluable && value is null)
        {
            switch (binary.NodeType)
            {
                case ExpressionType.Equal:
                    builder.AppendLiteral(column);
                    builder.AppendLiteral(" IS NULL");
                    return;
                case ExpressionType.NotEqual:
                    builder.AppendLiteral(column);
                    builder.AppendLiteral(" IS NOT NULL");
                    return;
                default:
                    throw new NotSupportedException(
                        $"{UnsupportedPrefix}relational comparison with null ('{binary.NodeType}').");
            }
        }

        if (!evaluable)
            throw new NotSupportedException(
                $"{UnsupportedPrefix}the comparison value must be a constant or a captured variable "
                + $"(node '{right.NodeType}').");

        builder.AppendLiteral(column);
        builder.AppendLiteral(binary.NodeType switch
        {
            ExpressionType.Equal => " = ",
            ExpressionType.NotEqual => " <> ",
            ExpressionType.GreaterThan => " > ",
            ExpressionType.GreaterThanOrEqual => " >= ",
            ExpressionType.LessThan => " < ",
            ExpressionType.LessThanOrEqual => " <= ",
            _ => throw new NotSupportedException($"{UnsupportedPrefix}operator '{binary.NodeType}'."),
        });
        builder.AppendParameter(value);
    }

    private static BinaryExpression Flip(BinaryExpression binary)
    {
        ExpressionType flipped = binary.NodeType switch
        {
            ExpressionType.GreaterThan => ExpressionType.LessThan,
            ExpressionType.GreaterThanOrEqual => ExpressionType.LessThanOrEqual,
            ExpressionType.LessThan => ExpressionType.GreaterThan,
            ExpressionType.LessThanOrEqual => ExpressionType.GreaterThanOrEqual,
            _ => binary.NodeType,
        };
        return Expression.MakeBinary(flipped, binary.Right, binary.Left);
    }

    private static void AppendContains(
        MethodCallExpression call,
        ParameterExpression parameter,
        IReadOnlyDictionary<string, string> columns,
        SqlFragmentBuilder builder)
    {
        Expression collectionExpression;
        Expression itemExpression;
        if (call.Object is not null)
        {
            collectionExpression = call.Object;
            itemExpression = call.Arguments[0];
        }
        else
        {
            collectionExpression = call.Arguments[0];
            itemExpression = call.Arguments[1];
        }

        itemExpression = StripConvert(itemExpression);
        if (!IsEntityMember(itemExpression, parameter))
            throw new NotSupportedException(
                $"{UnsupportedPrefix}Contains must test an entity property against a captured collection.");
        string column = Column(columns, ((MemberExpression)itemExpression).Member.Name);

        if (!TryEvaluate(collectionExpression, out object? collectionValue) || collectionValue is null)
            throw new NotSupportedException(
                $"{UnsupportedPrefix}the Contains collection must be a captured variable "
                + $"(node '{collectionExpression.NodeType}').");

        var values = new List<object?>();
        foreach (object? item in (IEnumerable)collectionValue)
            values.Add(item);

        if (values.Count == 0)
        {
            // 空集合：Contains 恒假（EF 语义）；否定由外层 NOT 处理。
            builder.AppendLiteral("1 = 0");
            return;
        }

        builder.AppendLiteral(column);
        builder.AppendLiteral(" IN (");
        for (int i = 0; i < values.Count; i++)
        {
            if (i > 0)
                builder.AppendLiteral(", ");
            builder.AppendParameter(values[i]);
        }

        builder.AppendLiteral(")");
    }

    private static void AppendStringEquals(
        MethodCallExpression call,
        ParameterExpression parameter,
        IReadOnlyDictionary<string, string> columns,
        SqlFragmentBuilder builder)
    {
        if (call.Arguments.Count != 2)
            throw new NotSupportedException(
                $"{UnsupportedPrefix}string.Equals overloads with a StringComparison are outside the bounded subset.");

        Expression left = StripConvert(call.Arguments[0]);
        Expression right = StripConvert(call.Arguments[1]);
        bool leftIsMember = IsEntityMember(left, parameter);
        bool rightIsMember = IsEntityMember(right, parameter);

        if (leftIsMember == rightIsMember)
            throw new NotSupportedException(
                $"{UnsupportedPrefix}string.Equals must pair an entity property with a value.");

        if (!leftIsMember)
            (left, right) = (right, left);

        string column = Column(columns, ((MemberExpression)left).Member.Name);
        if (!TryEvaluate(right, out object? value))
            throw new NotSupportedException(
                $"{UnsupportedPrefix}string.Equals arguments must include a constant or captured value.");

        if (value is null)
        {
            builder.AppendLiteral(column);
            builder.AppendLiteral(" IS NULL");
            return;
        }

        builder.AppendLiteral(column);
        builder.AppendLiteral(" = ");
        builder.AppendParameter(value);
    }

    private static bool IsContains(MethodCallExpression call)
    {
        if (call.Method.Name != nameof(Enumerable.Contains))
            return false;

        if (call.Object is not null)
        {
            // ICollection<T>.Contains / List<T>.Contains
            return call.Arguments.Count == 1
                && call.Object.Type != typeof(string);
        }

        // Enumerable.Contains(source, item)；数组/span also bind to MemoryExtensions.Contains
        // (C# 13 span preference) — both are static with (collection, item) shape.
        return call.Arguments.Count == 2
            && (call.Method.DeclaringType == typeof(Enumerable)
                || call.Method.DeclaringType == typeof(MemoryExtensions));
    }

    private static bool IsStringEquals(MethodCallExpression call)
        => call.Method.Name == nameof(string.Equals)
            && call.Method.DeclaringType == typeof(string)
            && call.Object is null;

    private static bool IsInstanceEquals(MethodCallExpression call)
        => call.Object is not null
            && call.Method.Name == nameof(Equals)
            && call.Arguments.Count == 1
            && call.Object.Type != typeof(string);

    /// <summary><c>e.Prop.Equals(value)</c>（EF 仓储的按键读谓词形态）按等值比较翻译。</summary>
    private static void AppendInstanceEquals(
        MethodCallExpression call,
        ParameterExpression parameter,
        IReadOnlyDictionary<string, string> columns,
        SqlFragmentBuilder builder)
    {
        Expression left = StripConvert(call.Object!);
        Expression right = StripConvert(call.Arguments[0]);
        if (left.Type != right.Type)
            throw new NotSupportedException(
                $"{UnsupportedPrefix}instance Equals must compare an entity property with a value of the same type "
                + $"('{left.Type.Name}' vs '{right.Type.Name}').");

        AppendComparison(Expression.MakeBinary(ExpressionType.Equal, left, right), parameter, columns, builder);
    }

    private static bool IsEntityMember(Expression expression, ParameterExpression parameter)
        => StripConvert(expression) is MemberExpression { Expression: not null } member
            && member.Expression == parameter;

    private static string Column(IReadOnlyDictionary<string, string> columns, string propertyName)
        => columns.TryGetValue(propertyName, out string? column)
            ? column
            : throw new NotSupportedException(
                $"Property '{propertyName}' is not mapped for the PalORM entity (no column in the compile-time registration).");

    private static Expression StripConvert(Expression expression)
    {
        while (expression is UnaryExpression { NodeType: ExpressionType.Convert } unary)
            expression = unary.Operand;
        return expression;
    }

    private static bool ReferencesParameter(Expression expression, ParameterExpression parameter)
    {
        var finder = new ParameterFinder(parameter);
        finder.Visit(expression);
        return finder.Found;
    }

    private static bool EvaluateBooleanConstant(Expression expression)
    {
        if (!TryEvaluate(expression, out object? value) || value is not bool flag)
            throw new NotSupportedException(
                $"{UnsupportedPrefix}the predicate must produce a boolean condition (node '{expression.NodeType}').");
        return flag;
    }

    /// <summary>闭包/常量求值（JIT-verified only）：只接受常量、静态成员、rooted at
    /// 常量/静态成员的成员链、隐式 Convert 与 <c>new[] { … }</c> 数组初始化；其余形态视为不可求值。</summary>
    private static bool TryEvaluate(Expression expression, out object? value)
    {
        switch (expression)
        {
            case ConstantExpression constant:
                value = constant.Value;
                return true;

            case MemberExpression member:
                object? target = null;
                if (member.Expression is not null && !TryEvaluate(member.Expression, out target))
                {
                    value = null;
                    return false;
                }

                switch (member.Member)
                {
                    case FieldInfo field:
                        value = field.GetValue(target);
                        return true;
                    case PropertyInfo property:
                        value = property.GetValue(target);
                        return true;
                    default:
                        value = null;
                        return false;
                }

            case UnaryExpression { NodeType: ExpressionType.Convert } unary:
                return TryEvaluate(unary.Operand, out value);

            // Arrays bound to MemoryExtensions.Contains surface as a span op_Implicit call
            // in the expression tree; the span is only a view, so evaluate the source array.
            case MethodCallExpression { Method.Name: "op_Implicit", Arguments.Count: 1 } implicitCall
                when implicitCall.Method.IsStatic
                    && implicitCall.Method.DeclaringType is { IsGenericType: true } declaring
                    && (declaring.GetGenericTypeDefinition() == typeof(ReadOnlySpan<>)
                        || declaring.GetGenericTypeDefinition() == typeof(Span<>)):
                return TryEvaluate(implicitCall.Arguments[0], out value);

            case NewArrayExpression { NodeType: ExpressionType.NewArrayInit } array:
                var items = new object?[array.Expressions.Count];
                for (int i = 0; i < items.Length; i++)
                {
                    if (!TryEvaluate(array.Expressions[i], out object? item))
                    {
                        value = null;
                        return false;
                    }

                    items[i] = item;
                }

                value = items;
                return true;

            default:
                value = null;
                return false;
        }
    }

    private sealed class ParameterFinder : ExpressionVisitor
    {
        private readonly ParameterExpression _parameter;

        public ParameterFinder(ParameterExpression parameter) => _parameter = parameter;

        public bool Found { get; private set; }

        protected override Expression VisitParameter(ParameterExpression node)
        {
            if (node == _parameter)
                Found = true;
            return node;
        }
    }

    private sealed class SqlFragmentBuilder
    {
        private readonly List<object?> _arguments = new();
        private readonly StringBuilder _format = new();

        public void AppendLiteral(string text) => _format.Append(text);

        public void AppendParameter(object? value)
        {
            _format.Append('{').Append(_arguments.Count).Append('}');
            _arguments.Add(value);
        }

        public PalOrmSqlFragment Build()
            => new(_format.ToString(), _arguments.ToArray());
    }
}
