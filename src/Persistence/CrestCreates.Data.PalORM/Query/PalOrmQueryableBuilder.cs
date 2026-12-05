using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.DbContextProvider.Abstract;
using PalORM;

namespace CrestCreates.Data.PalORM.Query;

/// <summary>
/// <see cref="IQueryableBuilder{TEntity}"/> 的有界 PalORM 实现：仓储在创建时注入
/// 强制谓词（租户/软删/数据权限），用户 <see cref="Where"/> 谓词经
/// <see cref="PalOrmExpressionTranslator"/> 翻译为参数化条件。所有条件以
/// <see cref="QueryBuilder{T}.Where(FormattableString)"/> 的 DefaultFilter 语义并入
/// WHERE 组，OR 无法绕过；count/any 与页查询共用同一组片段（<see cref="PalOrmSqlFragment.CombineAnd"/>）。
/// <para>不在有界面内的成员（Include/ThenInclude/Distinct/IgnoreQueryFilters/GetNativeQuery）
/// 确定性 <see cref="NotSupportedException"/>；<see cref="Select{TResult}"/> 按内存投影实现
/// （JIT-only，PalORM 部分投影不可执行）。</para>
/// </summary>
internal sealed class PalOrmQueryableBuilder<TEntity, TProvider> : IQueryableBuilder<TEntity>
    where TEntity : class, new()
    where TProvider : IDbProvider
{
    private readonly DataSession<TProvider> _session;
    private readonly List<PalOrmSqlFragment> _enforced;
    private readonly List<PalOrmSqlFragment> _filters = new();
    private QueryBuilder<TEntity> _inner;

    internal PalOrmQueryableBuilder(DataSession<TProvider> session, IReadOnlyList<PalOrmSqlFragment> enforced)
    {
        _session = session;
        _enforced = new List<PalOrmSqlFragment>(enforced);
        _inner = session.From<TEntity>();
        foreach (PalOrmSqlFragment fragment in _enforced)
            _inner = _inner.Where(fragment.ToFormattableString());
    }

    private PalOrmQueryableBuilder(DataSession<TProvider> session, List<PalOrmSqlFragment> enforced,
        List<PalOrmSqlFragment> filters, QueryBuilder<TEntity> inner)
    {
        _session = session;
        _enforced = enforced;
        _filters = filters;
        _inner = inner;
    }

    internal PalOrmQueryableBuilder<TEntity, TProvider> Clone()
        => new(_session, new List<PalOrmSqlFragment>(_enforced), new List<PalOrmSqlFragment>(_filters), _inner);

    internal PalOrmQueryableBuilder<TEntity, TProvider> SkipEntities(int count)
    {
        _inner = _inner.Skip(count);
        return this;
    }

    internal PalOrmQueryableBuilder<TEntity, TProvider> TakeEntities(int count)
    {
        _inner = _inner.Take(count);
        return this;
    }

    internal PalOrmSqlFragment BuildCombinedFilter()
        => PalOrmSqlFragment.CombineAnd(_enforced.Concat(_filters).ToList());

    internal PalOrmQueryableBuilder<TEntity, TProvider> WhereFragment(PalOrmSqlFragment fragment)
    {
        _filters.Add(fragment);
        _inner = _inner.Where(fragment.ToFormattableString());
        return this;
    }

    internal async Task<List<TEntity>> ToListEntriesAsync(CancellationToken cancellationToken)
        => await _inner.ToListAsync(cancellationToken).ConfigureAwait(false);

    public IQueryableBuilder<TEntity> Where(Expression<Func<TEntity, bool>> predicate)
    {
        PalOrmSqlFragment fragment = PalOrmExpressionTranslator.Translate<TEntity, TProvider>(predicate);
        _filters.Add(fragment);
        _inner = _inner.Where(fragment.ToFormattableString());
        return this;
    }

    public IQueryableBuilder<TEntity> WhereIf(bool condition, Expression<Func<TEntity, bool>> predicate)
        => condition ? Where(predicate) : this;

    public IQueryableBuilder<TEntity> OrderBy<TKey>(Expression<Func<TEntity, TKey>> keySelector)
    {
        _inner = _inner.OrderBy(keySelector);
        return this;
    }

    public IQueryableBuilder<TEntity> OrderByDescending<TKey>(Expression<Func<TEntity, TKey>> keySelector)
    {
        _inner = _inner.OrderByDescending(keySelector);
        return this;
    }

    public IQueryableBuilder<TEntity> ThenBy<TKey>(Expression<Func<TEntity, TKey>> keySelector)
    {
        _inner = _inner.ThenBy(keySelector);
        return this;
    }

    public IQueryableBuilder<TEntity> ThenByDescending<TKey>(Expression<Func<TEntity, TKey>> keySelector)
    {
        _inner = _inner.ThenByDescending(keySelector);
        return this;
    }

    public IQueryableBuilder<TEntity> Skip(int count)
    {
        _inner = _inner.Skip(count);
        return this;
    }

    public IQueryableBuilder<TEntity> Take(int count)
    {
        _inner = _inner.Take(count);
        return this;
    }

    public IQueryableBuilder<TEntity> Page(int pageIndex, int pageSize)
    {
        _inner = _inner.Skip(pageIndex * pageSize).Take(pageSize);
        return this;
    }

    public IQueryableBuilder<TEntity> Include<TProperty>(Expression<Func<TEntity, TProperty>> navigationPropertyPath)
        => throw Unsupported("Include");

    public IQueryableBuilder<TEntity> Include(string navigationPropertyPath)
        => throw Unsupported("Include");

    public IQueryableBuilder<TEntity> ThenInclude<TPreviousProperty, TProperty>(
        Expression<Func<TPreviousProperty, TProperty>> navigationPropertyPath)
        => throw Unsupported("ThenInclude");

    public IQueryableBuilder<TResult> Select<TResult>(Expression<Func<TEntity, TResult>> selector) where TResult : class
        => new PalOrmProjectionQueryableBuilder<TEntity, TResult, TProvider>(this, selector);

    public IQueryableBuilder<TEntity> Distinct()
        => throw Unsupported("Distinct");

    public Task<List<TEntity>> ToListAsync(CancellationToken cancellationToken = default)
        => _inner.ToListAsync(cancellationToken).AsTask();

    public Task<TEntity> FirstAsync(CancellationToken cancellationToken = default)
        => _inner.FirstAsync(cancellationToken).AsTask();

    public Task<TEntity?> FirstOrDefaultAsync(CancellationToken cancellationToken = default)
        => _inner.FirstOrDefaultAsync(cancellationToken).AsTask();

    public Task<TEntity> SingleAsync(CancellationToken cancellationToken = default)
        => _inner.SingleAsync(cancellationToken).AsTask();

    public Task<TEntity?> SingleOrDefaultAsync(CancellationToken cancellationToken = default)
        => _inner.SingleOrDefaultAsync(cancellationToken).AsTask();

    public async Task<bool> AnyAsync(CancellationToken cancellationToken = default)
        => await _session.AnyAsync<TEntity>(BuildCombinedFilter().ToFormattableString(), cancellationToken).ConfigureAwait(false);

    public async Task<bool> AnyAsync(Expression<Func<TEntity, bool>> predicate, CancellationToken cancellationToken = default)
    {
        var combined = new List<PalOrmSqlFragment>(_enforced);
        combined.AddRange(_filters);
        combined.Add(PalOrmExpressionTranslator.Translate<TEntity, TProvider>(predicate));
        return await _session.AnyAsync<TEntity>(PalOrmSqlFragment.CombineAnd(combined).ToFormattableString(), cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<int> CountAsync(CancellationToken cancellationToken = default)
        => (int)await CountEntitiesAsync(cancellationToken).ConfigureAwait(false);

    public Task<long> LongCountAsync(CancellationToken cancellationToken = default)
        => CountEntitiesAsync(cancellationToken);

    public async Task<PagedResult<TEntity>> ToPagedResultAsync(
        int pageIndex, int pageSize, CancellationToken cancellationToken = default)
    {
        long totalCount = await CountEntitiesAsync(cancellationToken).ConfigureAwait(false);
        List<TEntity> items = await _inner
            .Skip(pageIndex * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return new PagedResult<TEntity>
        {
            Items = items,
            TotalCount = totalCount,
            PageIndex = pageIndex,
            PageSize = pageSize,
        };
    }

    public IQueryableBuilder<TEntity> AsNoTracking() => this;

    public IQueryableBuilder<TEntity> IgnoreQueryFilters() => throw Unsupported("IgnoreQueryFilters");

    public object GetNativeQuery() => throw Unsupported("GetNativeQuery");

    internal async Task<long> CountEntitiesAsync(CancellationToken cancellationToken)
        => await _session
            .CountAsync<TEntity>(BuildCombinedFilter().ToFormattableString(), cancellationToken)
            .ConfigureAwait(false);

    private static NotSupportedException Unsupported(string member)
        => new($"PalORM repositories do not support '{member}' in the bounded query surface.");
}
