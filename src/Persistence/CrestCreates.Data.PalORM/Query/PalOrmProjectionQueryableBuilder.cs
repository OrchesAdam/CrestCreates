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
/// <see cref="PalOrmQueryableBuilder{TEntity, TProvider}"/> 之上的内存投影视图（JIT-only）：
/// PalORM 的部分投影只能 ToSql/AsDryRun 不可执行，故先按实体查询物化，再在内存应用
/// <c>selector</c>。跳过/取数在实体查询侧执行（行级投影语义与 EF 一致）；
/// 投影后的再过滤/再排序确定性 <see cref="NotSupportedException"/>。
/// </summary>
internal sealed class PalOrmProjectionQueryableBuilder<TEntity, TResult, TProvider> : IQueryableBuilder<TResult>
#if PALORM_RMC
    where TEntity : class
#else
    where TEntity : class, new()
#endif
    where TResult : class
    where TProvider : IDbProvider
{
    private readonly PalOrmQueryableBuilder<TEntity, TProvider> _source;
    private readonly Func<TEntity, TResult> _projector;
    private int _skip;
    private int _take = -1;

    internal PalOrmProjectionQueryableBuilder(
        PalOrmQueryableBuilder<TEntity, TProvider> source,
        Expression<Func<TEntity, TResult>> selector)
    {
        _source = source.Clone();
        _projector = selector.Compile();
    }

    private PalOrmQueryableBuilder<TEntity, TProvider> BuildEntityQuery()
    {
        PalOrmQueryableBuilder<TEntity, TProvider> query = _source;
        if (_skip > 0)
            query = query.SkipEntities(_skip);
        if (_take >= 0)
            query = query.TakeEntities(_take);
        return query;
    }

    private async Task<List<TResult>> ToListProjectedAsync(CancellationToken cancellationToken)
    {
        List<TEntity> entities = await BuildEntityQuery().ToListEntriesAsync(cancellationToken).ConfigureAwait(false);
        return entities.Select(_projector).ToList();
    }

    public IQueryableBuilder<TResult> Where(Expression<Func<TResult, bool>> predicate)
        => throw Unsupported("Where after Select");

    public IQueryableBuilder<TResult> WhereIf(bool condition, Expression<Func<TResult, bool>> predicate)
        => condition ? Where(predicate) : this;

    public IQueryableBuilder<TResult> OrderBy<TKey>(Expression<Func<TResult, TKey>> keySelector)
        => throw Unsupported("OrderBy after Select");

    public IQueryableBuilder<TResult> OrderByDescending<TKey>(Expression<Func<TResult, TKey>> keySelector)
        => throw Unsupported("OrderByDescending after Select");

    public IQueryableBuilder<TResult> ThenBy<TKey>(Expression<Func<TResult, TKey>> keySelector)
        => throw Unsupported("ThenBy after Select");

    public IQueryableBuilder<TResult> ThenByDescending<TKey>(Expression<Func<TResult, TKey>> keySelector)
        => throw Unsupported("ThenByDescending after Select");

    public IQueryableBuilder<TResult> Skip(int count)
    {
        _skip = count;
        return this;
    }

    public IQueryableBuilder<TResult> Take(int count)
    {
        _take = count;
        return this;
    }

    public IQueryableBuilder<TResult> Page(int pageIndex, int pageSize)
    {
        _skip = pageIndex * pageSize;
        _take = pageSize;
        return this;
    }

    public IQueryableBuilder<TResult> Include<TProperty>(Expression<Func<TResult, TProperty>> navigationPropertyPath)
        => throw Unsupported("Include");

    public IQueryableBuilder<TResult> Include(string navigationPropertyPath)
        => throw Unsupported("Include");

    public IQueryableBuilder<TResult> ThenInclude<TPreviousProperty, TProperty>(
        Expression<Func<TPreviousProperty, TProperty>> navigationPropertyPath)
        => throw Unsupported("ThenInclude");

    public IQueryableBuilder<TNewResult> Select<TNewResult>(Expression<Func<TResult, TNewResult>> selector)
        where TNewResult : class
        => throw Unsupported("Select after Select");

    public IQueryableBuilder<TResult> Distinct()
        => throw Unsupported("Distinct");

    public Task<List<TResult>> ToListAsync(CancellationToken cancellationToken = default)
        => ToListProjectedAsync(cancellationToken);

    public async Task<TResult> FirstAsync(CancellationToken cancellationToken = default)
        => (await ToListProjectedAsync(cancellationToken).ConfigureAwait(false)).First();

    public async Task<TResult?> FirstOrDefaultAsync(CancellationToken cancellationToken = default)
        => (await ToListProjectedAsync(cancellationToken).ConfigureAwait(false)).FirstOrDefault();

    public async Task<TResult> SingleAsync(CancellationToken cancellationToken = default)
        => (await ToListProjectedAsync(cancellationToken).ConfigureAwait(false)).Single();

    public async Task<TResult?> SingleOrDefaultAsync(CancellationToken cancellationToken = default)
        => (await ToListProjectedAsync(cancellationToken).ConfigureAwait(false)).SingleOrDefault();

    public async Task<bool> AnyAsync(CancellationToken cancellationToken = default)
        => (await ToListProjectedAsync(cancellationToken).ConfigureAwait(false)).Count > 0;

    public async Task<bool> AnyAsync(Expression<Func<TResult, bool>> predicate, CancellationToken cancellationToken = default)
        => (await ToListProjectedAsync(cancellationToken).ConfigureAwait(false)).Any(predicate.Compile());

    public async Task<int> CountAsync(CancellationToken cancellationToken = default)
        => (await ToListProjectedAsync(cancellationToken).ConfigureAwait(false)).Count;

    public async Task<long> LongCountAsync(CancellationToken cancellationToken = default)
        => (await ToListProjectedAsync(cancellationToken).ConfigureAwait(false)).Count;

    public async Task<PagedResult<TResult>> ToPagedResultAsync(
        int pageIndex, int pageSize, CancellationToken cancellationToken = default)
    {
        long totalCount = await _source.CountEntitiesAsync(cancellationToken).ConfigureAwait(false);
        var paged = _source.Clone().SkipEntities(pageIndex * pageSize).TakeEntities(pageSize);
        List<TEntity> entities = await paged.ToListEntriesAsync(cancellationToken).ConfigureAwait(false);
        return new PagedResult<TResult>
        {
            Items = entities.Select(_projector).ToList(),
            TotalCount = totalCount,
            PageIndex = pageIndex,
            PageSize = pageSize,
        };
    }

    public IQueryableBuilder<TResult> AsNoTracking() => this;

    public IQueryableBuilder<TResult> IgnoreQueryFilters() => throw Unsupported("IgnoreQueryFilters");

    public object GetNativeQuery() => throw Unsupported("GetNativeQuery");

    private static NotSupportedException Unsupported(string member)
        => new($"PalORM repositories do not support '{member}' in the bounded query surface.");
}
