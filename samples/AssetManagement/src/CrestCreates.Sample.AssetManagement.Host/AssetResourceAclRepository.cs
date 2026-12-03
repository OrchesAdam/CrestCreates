using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using CrestCreates.Core.Abstractions.Identity;
using CrestCreates.Domain.Permission;
using CrestCreates.Domain.Repositories;
using CrestCreates.Domain.Repositories.Permission;
using CrestCreates.Domain.Shared.DTOs;
using CrestCreates.Domain.Shared.Permissions;

namespace CrestCreates.Sample.AssetManagement.Host;

// The Asset host keeps the ACL rows in memory exactly like its grant repository; evaluation and
// management stay on the framework chain (ResourceAuthorizationService -> IResourceAclStore ->
// IResourceAclRepository). Identity stays Ordinal: rows whose stored identity columns do not
// round-trip through the canonical parsers remain invisible to reads and revocation.
public sealed class AssetResourceAclRepository : CrestRepositoryBase<ResourceAclEntry, Guid>, IResourceAclRepository
{
    private readonly ConcurrentDictionary<Guid, ResourceAclEntry> _entries = new();

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "The generic compatibility query surface is not used by the AOT authorization mainline; specialized ACL methods below are the only runtime authority calls.")]
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "The generic compatibility query surface is not used by the AOT authorization mainline; specialized ACL methods below are the only runtime authority calls.")]
    public override IQueryable<ResourceAclEntry> GetQueryableUnfiltered()
        => new EnumerableQuery<ResourceAclEntry>(_entries.Values.ToArray());

    public override Task<List<ResourceAclEntry>> GetListAsync(CancellationToken cancellationToken = default)
        => Task.FromResult(Snapshot(cancellationToken));

    public override Task<List<ResourceAclEntry>> GetListAsync(Expression<Func<ResourceAclEntry, bool>> predicate, CancellationToken cancellationToken = default)
        => Task.FromResult(Snapshot(cancellationToken).Where(predicate.Compile()).ToList());

    public override Task<List<ResourceAclEntry>> GetListAsync(Expression<Func<ResourceAclEntry, bool>> predicate, Expression<Func<ResourceAclEntry, object>> orderBy, bool ascending = true, CancellationToken cancellationToken = default)
        => Task.FromResult((ascending ? Snapshot(cancellationToken).Where(predicate.Compile()).OrderBy(orderBy.Compile()) : Snapshot(cancellationToken).Where(predicate.Compile()).OrderByDescending(orderBy.Compile())).ToList());

    public override Task<ResourceAclEntry?> GetAsync(Guid id, CancellationToken cancellationToken = default)
        => Task.FromResult(_entries.GetValueOrDefault(id));

    public override Task<ResourceAclEntry?> GetAsync(Expression<Func<ResourceAclEntry, bool>> predicate, CancellationToken cancellationToken = default)
        => Task.FromResult(Snapshot(cancellationToken).FirstOrDefault(predicate.Compile()));

    public override Task<ResourceAclEntry> InsertAsync(ResourceAclEntry entity, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_entries.TryAdd(entity.Id, entity))
            throw new InvalidOperationException($"Resource ACL entry '{entity.Id}' already exists.");
        return Task.FromResult(entity);
    }

    public override Task<IEnumerable<ResourceAclEntry>> InsertRangeAsync(IEnumerable<ResourceAclEntry> entities, CancellationToken cancellationToken = default)
    {
        var values = entities.ToArray();
        foreach (var entity in values)
            InsertAsync(entity, cancellationToken).GetAwaiter().GetResult();
        return Task.FromResult<IEnumerable<ResourceAclEntry>>(values);
    }

    public override Task<ResourceAclEntry> UpdateAsync(ResourceAclEntry entity, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _entries[entity.Id] = entity;
        return Task.FromResult(entity);
    }

    public override Task<IEnumerable<ResourceAclEntry>> UpdateRangeAsync(IEnumerable<ResourceAclEntry> entities, CancellationToken cancellationToken = default)
    {
        var values = entities.ToArray();
        foreach (var entity in values)
            _entries[entity.Id] = entity;
        return Task.FromResult<IEnumerable<ResourceAclEntry>>(values);
    }

    public override Task DeleteAsync(ResourceAclEntry entity, CancellationToken cancellationToken = default)
        => DeleteAsync(entity.Id, cancellationToken);

    public override Task DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _entries.TryRemove(id, out _);
        return Task.CompletedTask;
    }

    public override Task DeleteAsync(Guid id, string expectedStamp, CancellationToken cancellationToken = default)
        => DeleteAsync(id, cancellationToken);

    public override Task DeleteRangeAsync(IEnumerable<ResourceAclEntry> entities, CancellationToken cancellationToken = default)
    {
        foreach (var entity in entities)
            _entries.TryRemove(entity.Id, out _);
        return Task.CompletedTask;
    }

    public override Task DeleteRangeAsync(Expression<Func<ResourceAclEntry, bool>> predicate, CancellationToken cancellationToken = default)
    {
        foreach (var entity in Snapshot(cancellationToken).Where(predicate.Compile()))
            _entries.TryRemove(entity.Id, out _);
        return Task.CompletedTask;
    }

    public override Task<PagedResult<ResourceAclEntry>> GetPagedAsync(int pageIndex, int pageSize, CancellationToken cancellationToken = default)
        => Page(Snapshot(cancellationToken), pageIndex, pageSize);

    public override Task<PagedResult<ResourceAclEntry>> GetPagedAsync(int pageIndex, int pageSize, Expression<Func<ResourceAclEntry, bool>> predicate, CancellationToken cancellationToken = default)
        => Page(Snapshot(cancellationToken).Where(predicate.Compile()), pageIndex, pageSize);

    public override Task<PagedResult<ResourceAclEntry>> GetPagedAsync(int pageIndex, int pageSize, Expression<Func<ResourceAclEntry, bool>> predicate, Expression<Func<ResourceAclEntry, object>> orderBy, bool ascending = true, CancellationToken cancellationToken = default)
        => Page((ascending ? Snapshot(cancellationToken).Where(predicate.Compile()).OrderBy(orderBy.Compile()) : Snapshot(cancellationToken).Where(predicate.Compile()).OrderByDescending(orderBy.Compile())), pageIndex, pageSize);

    public override Task<PagedResult<ResourceAclEntry>> GetPagedAsync(int pageIndex, int pageSize, Expression<Func<ResourceAclEntry, object>> orderBy, bool ascending = true, CancellationToken cancellationToken = default)
        => Page(ascending ? Snapshot(cancellationToken).OrderBy(orderBy.Compile()) : Snapshot(cancellationToken).OrderByDescending(orderBy.Compile()), pageIndex, pageSize);

    public override Task<long> GetCountAsync(CancellationToken cancellationToken = default) => Task.FromResult((long)Snapshot(cancellationToken).Count);
    public override Task<long> GetCountAsync(Expression<Func<ResourceAclEntry, bool>> predicate, CancellationToken cancellationToken = default) => Task.FromResult((long)Snapshot(cancellationToken).Count(predicate.Compile()));
    public override Task<bool> AnyAsync(CancellationToken cancellationToken = default) => Task.FromResult(Snapshot(cancellationToken).Count != 0);
    public override Task<bool> AnyAsync(Expression<Func<ResourceAclEntry, bool>> predicate, CancellationToken cancellationToken = default) => Task.FromResult(Snapshot(cancellationToken).Any(predicate.Compile()));
    public override Task<bool> ExistsAsync(Guid id, CancellationToken cancellationToken = default) => Task.FromResult(_entries.ContainsKey(id));

    public Task<List<ResourceAclEntry>> GetListForResourcesAsync(
        TenantId tenantId,
        ResourceTypeRef resourceType,
        IReadOnlyCollection<ResourceId> resourceIds,
        PermissionName permissionName,
        CancellationToken cancellationToken = default)
    {
        var canonicalTenantId = tenantId.RequireValue();
        var canonicalType = resourceType.RequireValue();
        var canonicalPermissionName = permissionName.RequireValue();
        var canonicalIds = resourceIds.Select(id => id.RequireValue()).Distinct(StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal);
        if (canonicalIds.Count == 0)
            return Task.FromResult(new List<ResourceAclEntry>());

        var rows = Snapshot(cancellationToken)
            .Where(entry => string.Equals(entry.TenantId, canonicalTenantId, StringComparison.Ordinal) &&
                            string.Equals(entry.ResourceType, canonicalType, StringComparison.Ordinal) &&
                            canonicalIds.Contains(entry.ResourceId) &&
                            string.Equals(entry.PermissionName, canonicalPermissionName, StringComparison.Ordinal) &&
                            IsCanonicalRow(entry))
            .OrderBy(entry => entry.Id)
            .ToList();
        return Task.FromResult(rows);
    }

    public Task<List<ResourceAclEntry>> GetListByResourceAsync(
        TenantId tenantId,
        ResourceRef resource,
        CancellationToken cancellationToken = default)
    {
        var canonicalTenantId = tenantId.RequireValue();
        var canonicalType = resource.Type.RequireValue();
        var canonicalId = resource.Id.RequireValue();

        var rows = Snapshot(cancellationToken)
            .Where(entry => string.Equals(entry.TenantId, canonicalTenantId, StringComparison.Ordinal) &&
                            string.Equals(entry.ResourceType, canonicalType, StringComparison.Ordinal) &&
                            string.Equals(entry.ResourceId, canonicalId, StringComparison.Ordinal) &&
                            IsCanonicalRow(entry))
            .OrderBy(entry => entry.PermissionName, StringComparer.Ordinal)
            .ThenBy(entry => entry.Id)
            .ToList();
        return Task.FromResult(rows);
    }

    public Task<ResourceAclEntry?> FindAsync(
        TenantId tenantId,
        ResourceRef resource,
        PermissionName permissionName,
        SubjectRef subject,
        CancellationToken cancellationToken = default)
    {
        var canonicalTenantId = tenantId.RequireValue();
        var canonicalType = resource.Type.RequireValue();
        var canonicalId = resource.Id.RequireValue();
        var canonicalPermissionName = permissionName.RequireValue();
        var canonicalSubjectKey = subject.CanonicalKey;

        var entry = Snapshot(cancellationToken)
            .Where(row => string.Equals(row.TenantId, canonicalTenantId, StringComparison.Ordinal) &&
                          string.Equals(row.ResourceType, canonicalType, StringComparison.Ordinal) &&
                          string.Equals(row.ResourceId, canonicalId, StringComparison.Ordinal) &&
                          string.Equals(row.PermissionName, canonicalPermissionName, StringComparison.Ordinal) &&
                          row.SubjectKind == subject.Kind &&
                          string.Equals(row.SubjectKey, canonicalSubjectKey, StringComparison.Ordinal) &&
                          IsCanonicalRow(row))
            .OrderBy(row => row.Id)
            .FirstOrDefault();
        return Task.FromResult(entry);
    }

    public Task<int> DeleteForResourceAsync(
        TenantId tenantId,
        ResourceRef resource,
        CancellationToken cancellationToken = default)
    {
        var canonicalTenantId = tenantId.RequireValue();
        var canonicalType = resource.Type.RequireValue();
        var canonicalId = resource.Id.RequireValue();

        // Cleanup is addressed by the tenant/resource identity columns only; rows whose subject
        // columns are noncanonical are removed as well.
        var matches = Snapshot(cancellationToken)
            .Where(entry => string.Equals(entry.TenantId, canonicalTenantId, StringComparison.Ordinal) &&
                            string.Equals(entry.ResourceType, canonicalType, StringComparison.Ordinal) &&
                            string.Equals(entry.ResourceId, canonicalId, StringComparison.Ordinal))
            .ToList();
        foreach (var entry in matches)
            _entries.TryRemove(entry.Id, out _);
        return Task.FromResult(matches.Count);
    }

    private static bool IsCanonicalRow(ResourceAclEntry entry)
        => ResourceAclCanonicality.IsCanonical(
            entry.TenantId,
            entry.ResourceType,
            entry.ResourceId,
            entry.PermissionName,
            entry.SubjectKind,
            entry.SubjectKey,
            entry.Effect);

    private List<ResourceAclEntry> Snapshot(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return _entries.Values.ToList();
    }

    private static Task<PagedResult<ResourceAclEntry>> Page(IEnumerable<ResourceAclEntry> values, int pageIndex, int pageSize)
    {
        var list = values.ToList();
        return Task.FromResult(new PagedResult<ResourceAclEntry>(list.Skip(pageIndex * pageSize).Take(pageSize).ToList(), list.Count, pageIndex, pageSize));
    }
}
