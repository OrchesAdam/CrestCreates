using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.Data.PalORM.Query;
using CrestCreates.Data.PalORM.UnitOfWork;
using CrestCreates.Domain.DataFilter;
using CrestCreates.Domain.DomainEvents;
using CrestCreates.Domain.Exceptions;
using CrestCreates.Domain.Repositories;
using CrestCreates.Domain.Shared.DTOs;
using CrestCreates.Domain.Shared.Entities;
using CrestCreates.Domain.Shared.Entities.Auditing;
using CrestCreates.Domain.Shared.Enums;
using CrestCreates.MultiTenancy.Abstract;
using PalORM;
using Abstract = CrestCreates.DbContextProvider.Abstract;
using DataAbstractions = CrestCreates.Data.Abstractions;

namespace CrestCreates.Data.PalORM.Repositories;

/// <summary>
/// PalORM 有界仓储：派生 <see cref="CrestRepositoryBase{TEntity, TKey}"/>，实现
/// <see cref="ICrestRepositoryBase{TEntity, TKey}"/> 与
/// <see cref="IRepository{TEntity, TKey}"/>（Data.Abstractions）。
/// <para>读路径把租户/软删/数据权限谓词作为 builder 的强制过滤片段注入
/// <see cref="PalOrmQueryableBuilder{TEntity, TProvider}"/>；写路径全部为条件写——
/// WHERE = 主键 + 租户 + 归属 + 软删 live + 并发戳，0 行统一按
/// <see cref="CrestConcurrencyException"/>（「不存在或不可见」）fail-closed。</para>
/// <para>不在有界面内的成员确定性 <see cref="NotSupportedException"/>；无自治会话回退——
/// 仓储必须运行在 <see cref="PalOrmUnitOfWork{TProvider}"/> 的活动事务内（PORM-I02）。</para>
/// </summary>
public class PalOrmRepository<TEntity, TKey, TProvider> :
    CrestRepositoryBase<TEntity, TKey>,
    DataAbstractions.IRepository<TEntity, TKey>,
    IPalOrmQuerySource<TEntity>
    where TEntity : class, IEntity<TKey>
    where TKey : IEquatable<TKey>
    where TProvider : IDbProvider
{
    private static readonly bool HasTenantMarker = typeof(IMustHaveTenant).IsAssignableFrom(typeof(TEntity));
    private static readonly bool HasSoftDeleteMarker = typeof(ISoftDelete).IsAssignableFrom(typeof(TEntity));
    private static readonly bool HasStampMarker = typeof(IHasConcurrencyStamp).IsAssignableFrom(typeof(TEntity));
    private static readonly bool HasCreatorMarker = typeof(IHasCreator).IsAssignableFrom(typeof(TEntity));
    private static readonly bool HasOrganizationMarker = typeof(IMayHaveOrganization).IsAssignableFrom(typeof(TEntity));

    private readonly PalOrmUnitOfWork<TProvider> _unitOfWork;
    private readonly ICurrentUser? _currentUser;
    private readonly DataAbstractions.ICurrentUserProvider? _currentUserProvider;

    public PalOrmRepository(
        PalOrmUnitOfWork<TProvider> unitOfWork,
        ICurrentTenant? currentTenant = null,
        ICurrentUser? currentUser = null,
        DataAbstractions.ICurrentUserProvider? currentUserProvider = null,
        DataFilterState? dataFilterState = null)
    {
        _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
        _currentUser = currentUser;
        _currentUserProvider = currentUserProvider;
        CurrentTenant = currentTenant;
        DataFilterState = dataFilterState;
    }

    private Guid? CurrentUserId
    {
        get
        {
            if (_currentUser is not null && Guid.TryParse(_currentUser.Id, out Guid parsed))
                return parsed;
            return _currentUserProvider?.GetCurrentUserId();
        }
    }

    #region IQueryable 面（有界契约：不提供）

    public override IQueryable<TEntity> GetQueryableUnfiltered()
        => throw UnsupportedQueryable(nameof(GetQueryableUnfiltered));

    public override IQueryable<TEntity> GetQueryable()
        => throw UnsupportedQueryable(nameof(GetQueryable));

    private static NotSupportedException UnsupportedQueryable(string member)
        => new($"PalORM repositories do not expose IQueryable ('{member}' is outside the bounded contract). "
            + "Use AsQueryable() and the bounded IQueryableBuilder surface instead.");

    #endregion

    #region 读路径

    public override async Task<List<TEntity>> GetListAsync(CancellationToken cancellationToken = default)
    {
        using var linked = DataAbstractions.UnitOfWorkExecutionContext.CombineWithCurrent(cancellationToken, out CancellationToken effective);
        return await CreateBuilder().ToListEntriesAsync(effective).ConfigureAwait(false);
    }

    public override async Task<List<TEntity>> GetListAsync(
        Expression<Func<TEntity, bool>> predicate, CancellationToken cancellationToken = default)
    {
        using var linked = DataAbstractions.UnitOfWorkExecutionContext.CombineWithCurrent(cancellationToken, out CancellationToken effective);
        PalOrmQueryableBuilder<TEntity, TProvider> builder = CreateBuilder();
        builder.Where(predicate);
        return await builder.ToListEntriesAsync(effective).ConfigureAwait(false);
    }

    public override async Task<List<TEntity>> GetListAsync(
        Expression<Func<TEntity, bool>> predicate,
        Expression<Func<TEntity, object>> orderBy,
        bool ascending = true,
        CancellationToken cancellationToken = default)
    {
        using var linked = DataAbstractions.UnitOfWorkExecutionContext.CombineWithCurrent(cancellationToken, out CancellationToken effective);
        PalOrmQueryableBuilder<TEntity, TProvider> builder = CreateBuilder();
        builder.Where(predicate);
        if (ascending)
            builder.OrderBy(orderBy);
        else
            builder.OrderByDescending(orderBy);
        return await builder.ToListEntriesAsync(effective).ConfigureAwait(false);
    }

    public override async Task<TEntity?> GetAsync(TKey id, CancellationToken cancellationToken = default)
    {
        using var linked = DataAbstractions.UnitOfWorkExecutionContext.CombineWithCurrent(cancellationToken, out CancellationToken effective);
        PalOrmQueryableBuilder<TEntity, TProvider> builder = CreateBuilder();
        builder.WhereFragment(PrimaryKeyEqualsFragment(id));
        return await builder.FirstOrDefaultAsync(effective).ConfigureAwait(false);
    }

    public override async Task<TEntity?> GetAsync(
        Expression<Func<TEntity, bool>> predicate, CancellationToken cancellationToken = default)
    {
        using var linked = DataAbstractions.UnitOfWorkExecutionContext.CombineWithCurrent(cancellationToken, out CancellationToken effective);
        PalOrmQueryableBuilder<TEntity, TProvider> builder = CreateBuilder();
        builder.Where(predicate);
        return await builder.FirstOrDefaultAsync(effective).ConfigureAwait(false);
    }

    public async Task<List<TEntity>> GetByIdsAsync(IEnumerable<TKey> ids, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ids);
        List<TKey> idList = ids.ToList();
        if (idList.Count == 0)
            return new List<TEntity>();

        using var linked = DataAbstractions.UnitOfWorkExecutionContext.CombineWithCurrent(cancellationToken, out CancellationToken effective);
        PalOrmQueryableBuilder<TEntity, TProvider> builder = CreateBuilder();
        builder.WhereFragment(PrimaryKeyInFragment(idList));
        return await builder.ToListEntriesAsync(effective).ConfigureAwait(false);
    }

    public override async Task<long> GetCountAsync(CancellationToken cancellationToken = default)
    {
        using var linked = DataAbstractions.UnitOfWorkExecutionContext.CombineWithCurrent(cancellationToken, out CancellationToken effective);
        return await CreateBuilder().LongCountAsync(effective).ConfigureAwait(false);
    }

    public override async Task<long> GetCountAsync(
        Expression<Func<TEntity, bool>> predicate, CancellationToken cancellationToken = default)
    {
        using var linked = DataAbstractions.UnitOfWorkExecutionContext.CombineWithCurrent(cancellationToken, out CancellationToken effective);
        PalOrmQueryableBuilder<TEntity, TProvider> builder = CreateBuilder();
        builder.Where(predicate);
        return await builder.LongCountAsync(effective).ConfigureAwait(false);
    }

    public override async Task<bool> AnyAsync(CancellationToken cancellationToken = default)
    {
        using var linked = DataAbstractions.UnitOfWorkExecutionContext.CombineWithCurrent(cancellationToken, out CancellationToken effective);
        return await CreateBuilder().AnyAsync(effective).ConfigureAwait(false);
    }

    public override async Task<bool> AnyAsync(
        Expression<Func<TEntity, bool>> predicate, CancellationToken cancellationToken = default)
    {
        using var linked = DataAbstractions.UnitOfWorkExecutionContext.CombineWithCurrent(cancellationToken, out CancellationToken effective);
        PalOrmQueryableBuilder<TEntity, TProvider> builder = CreateBuilder();
        return await builder.AnyAsync(predicate, effective).ConfigureAwait(false);
    }

    public override async Task<bool> ExistsAsync(TKey id, CancellationToken cancellationToken = default)
    {
        using var linked = DataAbstractions.UnitOfWorkExecutionContext.CombineWithCurrent(cancellationToken, out CancellationToken effective);
        PalOrmQueryableBuilder<TEntity, TProvider> builder = CreateBuilder();
        builder.WhereFragment(PrimaryKeyEqualsFragment(id));
        return await builder.AnyAsync(effective).ConfigureAwait(false);
    }

    public override Task<PagedResult<TEntity>> GetPagedAsync(
        int pageIndex, int pageSize, CancellationToken cancellationToken = default)
        => GetPagedCoreAsync(pageIndex, pageSize, predicate: null, orderBy: null, ascending: true, cancellationToken);

    public override Task<PagedResult<TEntity>> GetPagedAsync(
        int pageIndex, int pageSize,
        Expression<Func<TEntity, bool>> predicate,
        CancellationToken cancellationToken = default)
        => GetPagedCoreAsync(pageIndex, pageSize, predicate, orderBy: null, ascending: true, cancellationToken);

    public override Task<PagedResult<TEntity>> GetPagedAsync(
        int pageIndex, int pageSize,
        Expression<Func<TEntity, bool>> predicate,
        Expression<Func<TEntity, object>> orderBy,
        bool ascending = true,
        CancellationToken cancellationToken = default)
        => GetPagedCoreAsync(pageIndex, pageSize, predicate, orderBy, ascending, cancellationToken);

    public override Task<PagedResult<TEntity>> GetPagedAsync(
        int pageIndex, int pageSize,
        Expression<Func<TEntity, object>> orderBy,
        bool ascending = true,
        CancellationToken cancellationToken = default)
        => GetPagedCoreAsync(pageIndex, pageSize, predicate: null, orderBy, ascending, cancellationToken);

    private async Task<PagedResult<TEntity>> GetPagedCoreAsync(
        int pageIndex, int pageSize,
        Expression<Func<TEntity, bool>>? predicate,
        Expression<Func<TEntity, object>>? orderBy,
        bool ascending,
        CancellationToken cancellationToken)
    {
        using var linked = DataAbstractions.UnitOfWorkExecutionContext.CombineWithCurrent(cancellationToken, out CancellationToken effective);
        PalOrmQueryableBuilder<TEntity, TProvider> builder = CreateBuilder();
        if (predicate is not null)
            builder.Where(predicate);

        if (orderBy is not null)
        {
            if (ascending)
                builder.OrderBy(orderBy);
            else
                builder.OrderByDescending(orderBy);
        }
        else
        {
            // 无显式排序时分页按主键稳定排序（计划 G3「分页顺序稳定」）。
            builder.OrderBy(PrimaryKeyOrderSelector());
        }

        Abstract.PagedResult<TEntity> page =
            await builder.ToPagedResultAsync(pageIndex, pageSize, effective).ConfigureAwait(false);
        return new PagedResult<TEntity>(page.Items, (int)page.TotalCount, page.PageIndex, page.PageSize);
    }

    #endregion

    #region 写路径：单实体

    public override async Task<TEntity> InsertAsync(TEntity entity, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entity);
        using var linked = DataAbstractions.UnitOfWorkExecutionContext.CombineWithCurrent(cancellationToken, out CancellationToken effective);
        DataSession<TProvider> session = RequireSession();

        ApplyInsertState(entity);
        await session.InsertAsync(entity, effective).ConfigureAwait(false);
        TrackDomainEvents(entity);
        return entity;
    }

    public override async Task<IEnumerable<TEntity>> InsertRangeAsync(
        IEnumerable<TEntity> entities, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entities);
        List<TEntity> list = entities.ToList();
        if (list.Count == 0)
            return list;

        using var linked = DataAbstractions.UnitOfWorkExecutionContext.CombineWithCurrent(cancellationToken, out CancellationToken effective);
        DataSession<TProvider> session = RequireSession();

        foreach (TEntity entity in list)
            ApplyInsertState(entity);
        await session.BulkInsertAsync(list, effective).ConfigureAwait(false);
        foreach (TEntity entity in list)
            TrackDomainEvents(entity);
        return list;
    }

    public override async Task<TEntity> UpdateAsync(TEntity entity, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entity);
        using var linked = DataAbstractions.UnitOfWorkExecutionContext.CombineWithCurrent(cancellationToken, out CancellationToken effective);
        DataSession<TProvider> session = RequireSession();

        EnsureSubmittedTenantOwnership(entity);
        await PreservePersistedCreationAuditAsync(session, entity, effective).ConfigureAwait(false);
        string? oldStamp = RotateConcurrencyStamp(entity);
        ApplyModificationAudit(entity);

        int affected = await ExecuteConditionalUpdateAsync(session, entity, BuildWriteGuardFragments(entity, oldStamp), effective)
            .ConfigureAwait(false);
        EnsureSingleRowWrite(affected, entity);
        TrackDomainEvents(entity);
        return entity;
    }

    public override async Task<IEnumerable<TEntity>> UpdateRangeAsync(
        IEnumerable<TEntity> entities, CancellationToken cancellationToken = default)
    {
        List<TEntity> list = entities?.ToList() ?? throw new ArgumentNullException(nameof(entities));
        await UpdateRangeCoreAsync(list, cancellationToken).ConfigureAwait(false);
        return list;
    }

    public override async Task DeleteAsync(TEntity entity, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entity);
        using var linked = DataAbstractions.UnitOfWorkExecutionContext.CombineWithCurrent(cancellationToken, out CancellationToken effective);
        DataSession<TProvider> session = RequireSession();

        EnsureSubmittedTenantOwnership(entity);

        if (entity is ISoftDelete softDelete)
        {
            if (softDelete.IsDeleted)
                return;

            // 软删 = 条件 UPDATE（EF AuditInterceptor Deleted 分支同字段；戳轮换见 P3 D6）。
            await PreservePersistedCreationAuditAsync(session, entity, effective).ConfigureAwait(false);
            string? oldStamp = ApplySoftDeleteState(softDelete);
            int affected = await ExecuteConditionalUpdateAsync(session, entity, BuildWriteGuardFragments(entity, oldStamp), effective)
                .ConfigureAwait(false);
            EnsureSingleRowWrite(affected, entity);
            TrackDomainEvents(entity);
            return;
        }

        // 物理删：带戳实体把当前戳作为旧戳谓词（对应 EF 的 OriginalValue 语义）。
        string? deleteStamp = (entity as IHasConcurrencyStamp)?.ConcurrencyStamp;
        int deleted = await ExecuteConditionalDeleteAsync(session, entity.Id, BuildWriteGuardFragments(entity, deleteStamp), effective)
            .ConfigureAwait(false);
        EnsureSingleRowWrite(deleted, entity);
        TrackDomainEvents(entity);
    }

    public override async Task DeleteAsync(TKey id, CancellationToken cancellationToken = default)
    {
        TEntity? entity = await GetAsync(id, cancellationToken).ConfigureAwait(false);
        if (entity is null)
            return;
        await DeleteAsync(entity, cancellationToken).ConfigureAwait(false);
    }

    public override async Task DeleteAsync(TKey id, string expectedStamp, CancellationToken cancellationToken = default)
    {
        if (!HasStampMarker)
        {
            await DeleteAsync(id, cancellationToken).ConfigureAwait(false);
            return;
        }

        using var linked = DataAbstractions.UnitOfWorkExecutionContext.CombineWithCurrent(cancellationToken, out CancellationToken effective);
        DataSession<TProvider> session = RequireSession();

        if (!HasSoftDeleteMarker)
        {
            // 无预读：expectedStamp 直接进条件写；0 行即「不存在或不可见」。
            int deleted = await ExecuteConditionalDeleteAsync(
                    session, id, BuildKeyWriteGuardFragments(expectedStamp), effective)
                .ConfigureAwait(false);
            if (deleted == 0)
                throw new CrestConcurrencyException(typeof(TEntity).Name, id);
            return;
        }

        // 软删：与 EF DeleteStampedTrackedAsync 同构——按过滤读，读不到即并发失败；
        // 读到的实体走条件 UPDATE，guard 用调用方提供的 expectedStamp。
        TEntity? entity = await GetAsync(id, cancellationToken).ConfigureAwait(false);
        if (entity is null)
            throw new CrestConcurrencyException(typeof(TEntity).Name, id);

        ApplySoftDeleteState((ISoftDelete)entity);
        int affected = await ExecuteConditionalUpdateAsync(
                session, entity, BuildWriteGuardFragments(entity, expectedStamp), effective)
            .ConfigureAwait(false);
        if (affected == 0)
            throw new CrestConcurrencyException(typeof(TEntity).Name, id);
        TrackDomainEvents(entity);
    }

    public async Task DeleteByIdAsync(TKey id, CancellationToken cancellationToken = default)
        => await DeleteAsync(id, cancellationToken).ConfigureAwait(false);

    #endregion

    #region 写路径：范围

    public override async Task DeleteRangeAsync(
        IEnumerable<TEntity> entities, CancellationToken cancellationToken = default)
    {
        List<TEntity> list = entities?.ToList() ?? throw new ArgumentNullException(nameof(entities));
        await DeleteRangeEntitiesCoreAsync(list, cancellationToken).ConfigureAwait(false);
    }

    public override async Task DeleteRangeAsync(
        Expression<Func<TEntity, bool>> predicate, CancellationToken cancellationToken = default)
        => await DeleteRangePredicateCoreAsync(predicate, cancellationToken).ConfigureAwait(false);

    public async Task<int> DeleteByIdsAsync(IEnumerable<TKey> ids, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ids);
        return await DeleteByIdsCoreAsync(ids.ToList(), cancellationToken).ConfigureAwait(false);
    }

    private async Task<int> UpdateRangeCoreAsync(List<TEntity> list, CancellationToken cancellationToken)
    {
        if (list.Count == 0)
            return 0;

        using var linked = DataAbstractions.UnitOfWorkExecutionContext.CombineWithCurrent(cancellationToken, out CancellationToken effective);
        DataSession<TProvider> session = RequireSession();

        ThrowIfRangeUpdateNeedsPerRowGuard();
        foreach (TEntity entity in list)
        {
            ApplyModificationAudit(entity);
            TrackDomainEvents(entity);
        }

        long affected = await session.BulkUpdateAsync(list, batchSize: 0, effective).ConfigureAwait(false);
        return (int)affected;
    }

    private async Task<int> DeleteRangeEntitiesCoreAsync(List<TEntity> list, CancellationToken cancellationToken)
    {
        if (list.Count == 0)
            return 0;

        ThrowIfRangeDeleteNeedsPerRowGuard();

        var ids = new List<TKey>(list.Count);
        foreach (TEntity entity in list)
        {
            // 与 EF liveEntities 口径一致：载荷中已软删的实体不参与批量删除。
            if (entity is ISoftDelete { IsDeleted: true })
                continue;
            ids.Add(entity.Id);
        }

        if (ids.Count == 0)
            return 0;
        return await DeleteByIdsCoreAsync(ids, cancellationToken).ConfigureAwait(false);
    }

    private async Task<int> DeleteRangePredicateCoreAsync(
        Expression<Func<TEntity, bool>> predicate, CancellationToken cancellationToken)
    {
        ThrowIfRangeDeleteNeedsPerRowGuard();

        using var linked = DataAbstractions.UnitOfWorkExecutionContext.CombineWithCurrent(cancellationToken, out CancellationToken effective);
        DataSession<TProvider> session = RequireSession();

        List<PalOrmSqlFragment> fragments = BuildEnforcedReadFilters();
        fragments.Add(PalOrmExpressionTranslator.Translate<TEntity, TProvider>(predicate));
        PalOrmSqlFragment where = PalOrmSqlFragment.CombineAnd(fragments);
        QueryBuilder<TEntity> query = session.From<TEntity>().Where(where.ToFormattableString());

        if (HasSoftDeleteMarker)
        {
            query = query
                .Set(nameof(ISoftDelete.IsDeleted), true)
                .Set(nameof(ISoftDelete.DeletionTime), (DateTime?)DateTime.UtcNow);
            if (CurrentUserId is { } userId)
                query = query.Set(nameof(ISoftDelete.DeleterId), (Guid?)userId);
            return await query.ExecuteUpdateAsync(effective).ConfigureAwait(false);
        }

        return await query.ExecuteDeleteAsync(effective).ConfigureAwait(false);
    }

    private async Task<int> DeleteByIdsCoreAsync(IReadOnlyList<TKey> ids, CancellationToken cancellationToken)
    {
        if (ids.Count == 0)
            return 0;

        using var linked = DataAbstractions.UnitOfWorkExecutionContext.CombineWithCurrent(cancellationToken, out CancellationToken effective);
        DataSession<TProvider> session = RequireSession();

        List<PalOrmSqlFragment> fragments = BuildEnforcedReadFilters();
        fragments.Add(PrimaryKeyInFragment(ids));
        PalOrmSqlFragment where = PalOrmSqlFragment.CombineAnd(fragments);
        QueryBuilder<TEntity> query = session.From<TEntity>().Where(where.ToFormattableString());

        if (HasSoftDeleteMarker)
        {
            query = query
                .Set(nameof(ISoftDelete.IsDeleted), true)
                .Set(nameof(ISoftDelete.DeletionTime), (DateTime?)DateTime.UtcNow);
            if (CurrentUserId is { } userId)
                query = query.Set(nameof(ISoftDelete.DeleterId), (Guid?)userId);
            return await query.ExecuteUpdateAsync(effective).ConfigureAwait(false);
        }

        return await query.ExecuteDeleteAsync(effective).ConfigureAwait(false);
    }

    #endregion

    #region IRepository（Data.Abstractions）显式桥接

    Abstract.IQueryableBuilder<TEntity> DataAbstractions.IRepository<TEntity>.AsQueryable() => CreateBuilder();

    async Task<List<TEntity>> DataAbstractions.IRepository<TEntity>.GetAllAsync(CancellationToken cancellationToken)
        => await GetListAsync(cancellationToken).ConfigureAwait(false);

    async Task<List<TEntity>> DataAbstractions.IRepository<TEntity>.FindAsync(
        Expression<Func<TEntity, bool>> predicate, CancellationToken cancellationToken)
        => await GetListAsync(predicate, cancellationToken).ConfigureAwait(false);

    async Task<TEntity?> DataAbstractions.IRepository<TEntity>.FirstOrDefaultAsync(
        Expression<Func<TEntity, bool>> predicate, CancellationToken cancellationToken)
        => await GetAsync(predicate, cancellationToken).ConfigureAwait(false);

    async Task<int> DataAbstractions.IRepository<TEntity>.CountAsync(
        Expression<Func<TEntity, bool>>? predicate, CancellationToken cancellationToken)
    {
        using var linked = DataAbstractions.UnitOfWorkExecutionContext.CombineWithCurrent(cancellationToken, out CancellationToken effective);
        PalOrmQueryableBuilder<TEntity, TProvider> builder = CreateBuilder();
        if (predicate is not null)
            builder.Where(predicate);
        return (int)await builder.LongCountAsync(effective).ConfigureAwait(false);
    }

    async Task<long> DataAbstractions.IRepository<TEntity>.LongCountAsync(
        Expression<Func<TEntity, bool>>? predicate, CancellationToken cancellationToken)
    {
        using var linked = DataAbstractions.UnitOfWorkExecutionContext.CombineWithCurrent(cancellationToken, out CancellationToken effective);
        PalOrmQueryableBuilder<TEntity, TProvider> builder = CreateBuilder();
        if (predicate is not null)
            builder.Where(predicate);
        return await builder.LongCountAsync(effective).ConfigureAwait(false);
    }

    async Task<TEntity> DataAbstractions.IRepository<TEntity>.AddAsync(TEntity entity, CancellationToken cancellationToken)
        => await InsertAsync(entity, cancellationToken).ConfigureAwait(false);

    async Task DataAbstractions.IRepository<TEntity>.AddRangeAsync(IEnumerable<TEntity> entities, CancellationToken cancellationToken)
        => await InsertRangeAsync(entities, cancellationToken).ConfigureAwait(false);

    async Task<int> DataAbstractions.IRepository<TEntity>.UpdateRangeAsync(
        IEnumerable<TEntity> entities, CancellationToken cancellationToken)
    {
        List<TEntity> list = entities?.ToList() ?? throw new ArgumentNullException(nameof(entities));
        return await UpdateRangeCoreAsync(list, cancellationToken).ConfigureAwait(false);
    }

    async Task<int> DataAbstractions.IRepository<TEntity>.DeleteRangeAsync(
        IEnumerable<TEntity> entities, CancellationToken cancellationToken)
    {
        List<TEntity> list = entities?.ToList() ?? throw new ArgumentNullException(nameof(entities));
        return await DeleteRangeEntitiesCoreAsync(list, cancellationToken).ConfigureAwait(false);
    }

    async Task<int> DataAbstractions.IRepository<TEntity>.DeleteAsync(
        Expression<Func<TEntity, bool>> predicate, CancellationToken cancellationToken)
        => await DeleteRangePredicateCoreAsync(predicate, cancellationToken).ConfigureAwait(false);

    async Task<TEntity?> DataAbstractions.IRepository<TEntity, TKey>.GetByIdAsync(TKey id, CancellationToken cancellationToken)
        => await GetAsync(id, cancellationToken).ConfigureAwait(false);

    #endregion

    #region 强制过滤与写 guard

    /// <summary>创建带强制谓词（租户/软删/数据权限）的 typed 有界查询，供 Generated CRUD 消费。</summary>
    public IPalOrmTypedQuery<TEntity> CreateTypedQuery() => CreateBuilder();

    private DataSession<TProvider> RequireSession()
        => _unitOfWork.Session
            ?? throw new InvalidOperationException(
                "PalORM repositories require an active PalOrmUnitOfWork transaction; call the repository inside a unit of work "
                + "(no autonomous-session fallback by design, PORM-I02).");

    private PalOrmQueryableBuilder<TEntity, TProvider> CreateBuilder()
        => new(RequireSession(), BuildEnforcedReadFilters());

    /// <summary>读路径强制谓词：租户（与 EF GetQueryable 同 gate 语义）/软删 live/数据权限归属。</summary>
    private List<PalOrmSqlFragment> BuildEnforcedReadFilters()
    {
        var fragments = new List<PalOrmSqlFragment>();

        if (HasTenantMarker && DataFilterState?.IsEnabled<TenantFilter>() == true && CurrentTenant is not null)
        {
            string? tenantId = NormalizeTenantId(CurrentTenant.Id);
            fragments.Add(tenantId is null
                ? new PalOrmSqlFragment($"{Column(nameof(IMustHaveTenant.TenantId))} IS NULL", Array.Empty<object?>())
                : new PalOrmSqlFragment(
                    $"{Column(nameof(IMustHaveTenant.TenantId))} = {{0}}", new object?[] { tenantId }));
        }

        if (HasSoftDeleteMarker)
            fragments.Add(LiveRowFragment());

        fragments.AddRange(BuildScopeFragments());
        return fragments;
    }

    /// <summary>单实体写 guard：租户（实体已提交值，内存校验已通过）+ 归属 + live + 旧戳。</summary>
    private List<PalOrmSqlFragment> BuildWriteGuardFragments(TEntity entity, string? expectedOldStamp)
    {
        var fragments = new List<PalOrmSqlFragment>();

        if (HasTenantMarker)
        {
            string? submitted = NormalizeTenantId(((IMustHaveTenant)entity).TenantId);
            fragments.Add(submitted is null
                ? new PalOrmSqlFragment($"{Column(nameof(IMustHaveTenant.TenantId))} IS NULL", Array.Empty<object?>())
                : new PalOrmSqlFragment(
                    $"{Column(nameof(IMustHaveTenant.TenantId))} = {{0}}", new object?[] { submitted }));
        }

        fragments.AddRange(BuildScopeFragments());

        if (HasSoftDeleteMarker)
            fragments.Add(LiveRowFragment());

        if (expectedOldStamp is not null && HasStampMarker)
            fragments.Add(new PalOrmSqlFragment(
                $"{Column(nameof(IHasConcurrencyStamp.ConcurrencyStamp))} = {{0}}",
                new object?[] { expectedOldStamp }));

        return fragments;
    }

    /// <summary>按键写 guard（无实体）：租户取当前上下文（宿主只作用于共享行，与 EF 过滤读一致）。</summary>
    private List<PalOrmSqlFragment> BuildKeyWriteGuardFragments(string? expectedOldStamp)
    {
        var fragments = new List<PalOrmSqlFragment>();

        if (HasTenantMarker)
        {
            string? current = NormalizeTenantId(CurrentTenant?.Id);
            fragments.Add(current is null
                ? new PalOrmSqlFragment($"{Column(nameof(IMustHaveTenant.TenantId))} IS NULL", Array.Empty<object?>())
                : new PalOrmSqlFragment(
                    $"{Column(nameof(IMustHaveTenant.TenantId))} = {{0}}", new object?[] { current }));
        }

        fragments.AddRange(BuildScopeFragments());

        if (HasSoftDeleteMarker)
            fragments.Add(LiveRowFragment());

        if (expectedOldStamp is not null && HasStampMarker)
            fragments.Add(new PalOrmSqlFragment(
                $"{Column(nameof(IHasConcurrencyStamp.ConcurrencyStamp))} = {{0}}",
                new object?[] { expectedOldStamp }));

        return fragments;
    }

    /// <summary>数据权限归属谓词（与 EF DataPermissionFilter 同语义，缺失归属事实时 fail-closed）。</summary>
    private List<PalOrmSqlFragment> BuildScopeFragments()
    {
        var fragments = new List<PalOrmSqlFragment>();
        // Internal scopes (seeders, outbox consumers) have no authenticated principal; they keep
        // the tenant gate without ownership predicates. HTTP entry points now authenticate by default.
        if (_currentUser?.IsAuthenticated != true)
            return fragments;

        switch ((DataScope)_currentUser.DataScopeValue)
        {
            case DataScope.Self:
                if (HasCreatorMarker && Guid.TryParse(_currentUser.Id, out Guid selfUserId))
                    fragments.Add(new PalOrmSqlFragment(
                        $"{Column(nameof(IHasCreator.CreatorId))} = {{0}}", new object?[] { selfUserId }));
                else
                    fragments.Add(DenyScopeFragment());
                break;

            case DataScope.Organization:
                if (HasOrganizationMarker && _currentUser.OrganizationId is { } organizationId)
                    fragments.Add(new PalOrmSqlFragment(
                        $"{Column(nameof(IMayHaveOrganization.OrganizationId))} = {{0}}",
                        new object?[] { organizationId }));
                else
                    fragments.Add(DenyScopeFragment());
                break;

            case DataScope.OrganizationAndSub:
                if (HasOrganizationMarker && _currentUser.OrganizationIds is { Count: > 0 } organizationIds)
                    fragments.Add(BuildInFragment(Column(nameof(IMayHaveOrganization.OrganizationId)), organizationIds));
                else
                    fragments.Add(DenyScopeFragment());
                break;

            // No data_scope claim (0) keeps the historical tenant-scoped default.
            case 0:
            case DataScope.Tenant:
            case DataScope.All:
                break;

            default:
                fragments.Add(DenyScopeFragment());
                break;
        }

        return fragments;
    }

    private static PalOrmSqlFragment DenyScopeFragment()
        => new("1 = 0", Array.Empty<object?>());

    private static PalOrmSqlFragment LiveRowFragment()
        => new($"{Column(nameof(ISoftDelete.IsDeleted))} = FALSE", Array.Empty<object?>());

    #endregion

    #region 审计与租户盖戳

    /// <summary>Insert 状态（镜像 EF MultiTenancyInterceptor Added + AuditInterceptor Added 分支）。</summary>
    private void ApplyInsertState(TEntity entity)
    {
        // EF parity：EF Core 的 Guid 主键值生成器在 Added 状态客户端铸键；生成 CRUD 服务
        // 不预置 Id，空主键必须在插入前补齐，否则零 Guid 会静默入库（P4 S6 差分发现）。
        // 经 IEntityIdSetter 注入：保持 IEntity.Id 只读契约，且无反射（NativeAOT 安全）。
        if (entity.Id is Guid key && key == Guid.Empty && entity is IEntityIdSetter<TKey> idSetter)
            idSetter.SetId((TKey)(object)Guid.NewGuid());

        if (HasTenantMarker)
        {
            var mustHaveTenant = (IMustHaveTenant)entity;
            string? submitted = NormalizeTenantId(mustHaveTenant.TenantId);
            string? current = NormalizeTenantId(CurrentTenant?.Id);

            if (submitted is null)
            {
                if (current is null)
                    throw new InvalidOperationException(
                        "Cannot write IMustHaveTenant entity without a tenant: no tenant in current context.");
                mustHaveTenant.TenantId = current;
            }
            else if (current is not null && !string.Equals(submitted, current, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"Cannot write entity from tenant '{submitted}' while current tenant is '{current}'");
            }
        }

        if (entity is IAuditedEntity audited)
            AuditPropertySetter.SetCreationAudit(audited, DateTime.UtcNow, CurrentUserId);
    }

    /// <summary>Update 归属内存校验（租户真相 = ICurrentTenant.Id；与 EF EnsurePersistedTenantOwnershipAsync
    /// 的内存可判定部分一致——持久化归属由写 guard 的租户谓词兜底）。</summary>
    private void EnsureSubmittedTenantOwnership(TEntity entity)
    {
        if (!HasTenantMarker)
            return;

        string? submitted = NormalizeTenantId(((IMustHaveTenant)entity).TenantId);
        string? current = NormalizeTenantId(CurrentTenant?.Id);

        if (current is null)
        {
            if (submitted is null)
                throw new InvalidOperationException("Cannot write IMustHaveTenant entity without a persisted tenant id.");
            return;
        }

        if (!string.Equals(submitted, current, StringComparison.Ordinal))
            throw new InvalidOperationException(
                $"Cannot write {typeof(TEntity).Name} for tenant '{submitted ?? "<shared>"}' "
                + $"while the current tenant is '{current}'.");
    }

    private void ApplyModificationAudit(TEntity entity)
    {
        if (entity is not IAuditedEntity audited)
            return;

        audited.LastModificationTime = DateTime.UtcNow;
        if (CurrentUserId is { } userId)
            audited.LastModifierId = userId;
    }

    /// <summary>
    /// fork 的 UPDATE 写全部非主键列（含创建审计列）；EF 的 <c>PreserveCreationAudit</c>
    /// 语义是数据库创建列不被 Update 覆盖。以预读持久值还原，使「加载 → 修改 → 提交」
    /// 与 EF 观测等价；预读不构成授权（归属仍由写 guard 原子判定），行不存在时保持
    /// 0 行 fail-closed。
    /// </summary>
    private async Task PreservePersistedCreationAuditAsync(
        DataSession<TProvider> session, TEntity entity, CancellationToken cancellationToken)
    {
        if (entity is not IAuditedEntity target)
            return;

        // 与 EF EnsurePersistedTenantOwnershipAsync 同口径：按主键跨过滤读取（值只用于还原，不回传）。
        var builder = new PalOrmQueryableBuilder<TEntity, TProvider>(session, Array.Empty<PalOrmSqlFragment>());
        builder.WhereFragment(PrimaryKeyEqualsFragment(entity.Id));
        TEntity? persisted = await builder.FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (persisted is not IAuditedEntity source)
            return;

        target.CreationTime = source.CreationTime;
        target.CreatorId = source.CreatorId;
    }

    private static string? RotateConcurrencyStamp(TEntity entity)
    {
        if (entity is not IHasConcurrencyStamp stampEntity)
            return null;

        string oldStamp = stampEntity.ConcurrencyStamp;
        stampEntity.ConcurrencyStamp = Guid.NewGuid().ToString("N");
        return oldStamp;
    }

    /// <summary>软删状态（EF AuditInterceptor Deleted 分支同字段）+ 戳轮换；返回旧戳供 guard。</summary>
    private string? ApplySoftDeleteState(ISoftDelete softDelete)
    {
        var entity = (TEntity)softDelete;
        string? oldStamp = RotateConcurrencyStamp(entity);

        softDelete.IsDeleted = true;
        softDelete.DeletionTime = DateTime.UtcNow;
        if (CurrentUserId is { } userId)
            softDelete.DeleterId = userId;

        return oldStamp;
    }

    #endregion

    #region 条件写执行

    private static async Task<int> ExecuteConditionalUpdateAsync(
        DataSession<TProvider> session, TEntity entity, List<PalOrmSqlFragment> guard, CancellationToken cancellationToken)
        => guard.Count == 0
            ? await session.UpdateAsync(entity, cancellationToken).ConfigureAwait(false)
            : await session.UpdateAsync(entity, PalOrmSqlFragment.CombineAnd(guard).ToFormattableString(), cancellationToken)
                .ConfigureAwait(false);

    private static async Task<int> ExecuteConditionalDeleteAsync(
        DataSession<TProvider> session, object key, List<PalOrmSqlFragment> guard, CancellationToken cancellationToken)
        => guard.Count == 0
            ? await session.DeleteAsync<TEntity>(key, cancellationToken).ConfigureAwait(false)
            : await session.DeleteAsync<TEntity>(key, PalOrmSqlFragment.CombineAnd(guard).ToFormattableString(), cancellationToken)
                .ConfigureAwait(false);

    /// <summary>写失败统一语义：0 行 = 不存在或不可见（不暴露哪条谓词失败）。</summary>
    private static void EnsureSingleRowWrite(int affectedRows, TEntity entity)
    {
        if (affectedRows == 0)
            throw new CrestConcurrencyException(typeof(TEntity).Name, entity.Id);
    }

    #endregion

    #region 范围写 guard

    private void ThrowIfRangeUpdateNeedsPerRowGuard()
    {
        if (HasTenantMarker)
            throw new NotSupportedException(
                "UpdateRangeAsync does not support tenant-scoped entities; update them one by one "
                + "(per-row tenant/live/stamp guards are mandatory).");
        if (HasStampMarker)
            throw new NotSupportedException(
                "UpdateRangeAsync does not support entities with concurrency stamps. "
                + "Use UpdateAsync for concurrency-safe updates.");
        if (BuildScopeFragments().Count > 0)
            throw new NotSupportedException(
                "UpdateRangeAsync does not support data-scope ownership predicates. Update entities one by one.");
    }

    private static void ThrowIfRangeDeleteNeedsPerRowGuard()
    {
        if (HasTenantMarker)
            throw new NotSupportedException(
                "DeleteRangeAsync does not support tenant-scoped entities; delete them one by one "
                + "(per-row tenant/live/stamp guards are mandatory).");
        if (HasStampMarker)
            throw new NotSupportedException(
                "DeleteRangeAsync does not accept entities with concurrency stamps because the batch overload "
                + "has no per-row expectedStamp. Delete stamped entities one by one with DeleteAsync(id, expectedStamp).");
    }

    #endregion

    #region 片段与值形状

    private static string Column(string propertyName)
        => PalOrmExpressionTranslator.ResolveColumn<TEntity, TProvider>(propertyName);

    private static PalOrmSqlFragment PrimaryKeyEqualsFragment(TKey id)
        => new($"{Column(nameof(IEntity<TKey>.Id))} = {{0}}", new object?[] { id });

    private static PalOrmSqlFragment PrimaryKeyInFragment(IReadOnlyList<TKey> ids)
    {
        var format = new StringBuilder();
        format.Append(Column(nameof(IEntity<TKey>.Id))).Append(" IN (");
        var arguments = new object?[ids.Count];
        for (int i = 0; i < ids.Count; i++)
        {
            if (i > 0)
                format.Append(", ");
            format.Append('{').Append(i).Append('}');
            arguments[i] = ids[i];
        }

        format.Append(')');
        return new PalOrmSqlFragment(format.ToString(), arguments);
    }

    private static PalOrmSqlFragment BuildInFragment(string column, IReadOnlyList<Guid> values)
    {
        var format = new StringBuilder();
        format.Append(column).Append(" IN (");
        var arguments = new object?[values.Count];
        for (int i = 0; i < values.Count; i++)
        {
            if (i > 0)
                format.Append(", ");
            format.Append('{').Append(i).Append('}');
            arguments[i] = values[i];
        }

        format.Append(')');
        return new PalOrmSqlFragment(format.ToString(), arguments);
    }

    // P3 声明：表达式构造面为 JIT-verified only（计划 D5/§5，NativeAOT 未验证）。
    // TEntity 的 Id 成员由 IEntity<TKey> 约束静态可达，不存在被裁掉的额外成员。
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2026:RequiresUnreferencedCode",
        Justification = "Expression-tree construction is JIT-only by the P3 bounded-surface declaration; "
            + "the referenced Id member is statically reachable through the IEntity<TKey> constraint.")]
    private static Expression<Func<TEntity, object>> PrimaryKeyOrderSelector()
    {
        ParameterExpression parameter = Expression.Parameter(typeof(TEntity), "e");
        MemberExpression property = Expression.Property(parameter, nameof(IEntity<TKey>.Id));
        return Expression.Lambda<Func<TEntity, object>>(Expression.Convert(property, typeof(object)), parameter);
    }

    private static string? NormalizeTenantId(string? tenantId)
        => string.IsNullOrEmpty(tenantId) ? null : tenantId;

    #endregion

    private void TrackDomainEvents(TEntity entity)
    {
        if (entity is IHasDomainEvents hasDomainEvents && hasDomainEvents.DomainEvents.Count > 0)
            _unitOfWork.TrackEntity(hasDomainEvents);
    }
}

/// <summary>Guid 主键便捷形态。</summary>
public class PalOrmRepository<TEntity, TProvider> : PalOrmRepository<TEntity, Guid, TProvider>
    where TEntity : class, IEntity<Guid>
    where TProvider : IDbProvider
{
    public PalOrmRepository(
        PalOrmUnitOfWork<TProvider> unitOfWork,
        ICurrentTenant? currentTenant = null,
        ICurrentUser? currentUser = null,
        DataAbstractions.ICurrentUserProvider? currentUserProvider = null,
        DataFilterState? dataFilterState = null)
        : base(unitOfWork, currentTenant, currentUser, currentUserProvider, dataFilterState)
    {
    }
}
