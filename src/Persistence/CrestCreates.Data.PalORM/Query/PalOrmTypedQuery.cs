using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using CrestCreates.DbContextProvider.Abstract;

namespace CrestCreates.Data.PalORM.Query;

/// <summary>
/// 有界过滤操作符集合。<see cref="IPalOrmTypedQuery{TEntity}"/> 的编译期生成消费者
/// （Generated CRUD typed adapter）按此枚举直接构造参数化 SQL 片段——值不进入表达式树，
/// 不触发闭包求值，NativeAOT 可用。
/// </summary>
public enum PalOrmFilterOperator
{
    Equals,
    NotEquals,
    GreaterThan,
    GreaterThanOrEqual,
    LessThan,
    LessThanOrEqual,
    Contains,
    StartsWith,
    EndsWith,
    In,
    NotIn,
    IsNull,
    IsNotNull,
}

/// <summary>
/// PalORM 仓储的<b>值优先</b>有界查询面：在 <see cref="IQueryableBuilder{TEntity}"/> 之外提供
/// 强类型标量/集合过滤入口。选择器只用于静态解析列（成员访问），过滤值经参数占位进入 SQL，
/// 不接受任意表达式翻译，不提供伪 <c>IQueryable</c>。
/// <para>语义与 <c>PalOrmExpressionTranslator</c> 的有界子集对齐：等值 null 退化为
/// <c>IS [NOT] NULL</c>；字符串匹配为 <c>LIKE … ESCAPE '!'</c>；空集合的 In/NotIn
/// 恒假/恒真（EF 语义）；枚举按 PalORM 默认 TEXT 存储传字符串。</para>
/// </summary>
public interface IPalOrmTypedQuery<TEntity> : IQueryableBuilder<TEntity> where TEntity : class
{
    /// <summary>追加一个标量过滤条件（列 = selector 成员；值直接进入参数槽）。</summary>
    IPalOrmTypedQuery<TEntity> WhereValue<TKey>(
        Expression<Func<TEntity, TKey>> selector, PalOrmFilterOperator op, TKey value);

    /// <summary>追加一个集合过滤条件（仅 <see cref="PalOrmFilterOperator.In"/> / <see cref="PalOrmFilterOperator.NotIn"/>）。</summary>
    IPalOrmTypedQuery<TEntity> WhereValues<TKey>(
        Expression<Func<TEntity, TKey>> selector, PalOrmFilterOperator op, IReadOnlyList<TKey> values);

    /// <summary>追加一个 null 判定（仅 <see cref="PalOrmFilterOperator.IsNull"/> / <see cref="PalOrmFilterOperator.IsNotNull"/> 语义）。</summary>
    IPalOrmTypedQuery<TEntity> WhereNull<TKey>(
        Expression<Func<TEntity, TKey>> selector, bool isNull);
}

/// <summary>
/// 仓储向 Generated CRUD 服务暴露 PalORM 有界 typed 查询面的公共入口。非 PalORM 仓储
/// 不实现该接口，生成服务以确定性异常 fail-closed（无静默回退）。
/// </summary>
public interface IPalOrmQuerySource<TEntity> where TEntity : class
{
    /// <summary>创建带强制谓词（租户/软删/数据权限）的 typed 查询。</summary>
    IPalOrmTypedQuery<TEntity> CreateTypedQuery();
}
