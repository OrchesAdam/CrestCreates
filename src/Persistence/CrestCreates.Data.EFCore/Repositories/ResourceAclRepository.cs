using CrestCreates.Core.Abstractions.Identity;
using CrestCreates.Data.Abstractions;
using CrestCreates.DbContextProvider.Abstract;
using CrestCreates.Domain.DataFilter;
using CrestCreates.Domain.Permission;
using CrestCreates.Domain.Repositories.Permission;
using CrestCreates.Domain.Shared.Permissions;
using CrestCreates.MultiTenancy.Abstract;
using Microsoft.EntityFrameworkCore;

namespace CrestCreates.Data.EFCore.Repositories;

public class ResourceAclRepository : EfCoreRepositoryBase<ResourceAclEntry, Guid>, IResourceAclRepository
{
    public ResourceAclRepository(
        IDataBaseContext dbContext,
        ICurrentTenant currentTenant,
        DataFilterState dataFilterState)
        : base(dbContext, currentTenant, dataFilterState)
    {
    }

    public async Task<List<ResourceAclEntry>> GetListForResourcesAsync(
        TenantId tenantId,
        ResourceTypeRef resourceType,
        IReadOnlyCollection<ResourceId> resourceIds,
        PermissionName permissionName,
        CancellationToken cancellationToken = default)
    {
        using var linked = UnitOfWorkExecutionContext.CombineWithCurrent(cancellationToken, out var effective);
        var canonicalTenantId = tenantId.RequireValue();
        var canonicalType = resourceType.RequireValue();
        var canonicalPermissionName = permissionName.RequireValue();
        var canonicalIds = resourceIds.Select(id => id.RequireValue()).Distinct(StringComparer.Ordinal).ToArray();
        if (canonicalIds.Length == 0)
        {
            return new List<ResourceAclEntry>();
        }

        var candidates = await GetQueryable()
            .Where(entry => entry.TenantId == canonicalTenantId &&
                            entry.ResourceType == canonicalType &&
                            canonicalIds.Contains(entry.ResourceId) &&
                            entry.PermissionName == canonicalPermissionName)
            .OrderBy(entry => entry.Id)
            .ToListAsync(effective);
        return candidates.FindAll(entry =>
            string.Equals(entry.TenantId, canonicalTenantId, StringComparison.Ordinal) &&
            string.Equals(entry.ResourceType, canonicalType, StringComparison.Ordinal) &&
            string.Equals(entry.PermissionName, canonicalPermissionName, StringComparison.Ordinal) &&
            IsCanonicalRow(entry));
    }

    public async Task<List<ResourceAclEntry>> GetListByResourceAsync(
        TenantId tenantId,
        ResourceRef resource,
        CancellationToken cancellationToken = default)
    {
        using var linked = UnitOfWorkExecutionContext.CombineWithCurrent(cancellationToken, out var effective);
        var canonicalTenantId = tenantId.RequireValue();
        var canonicalType = resource.Type.RequireValue();
        var canonicalId = resource.Id.RequireValue();

        var candidates = await GetQueryable()
            .Where(entry => entry.TenantId == canonicalTenantId &&
                            entry.ResourceType == canonicalType &&
                            entry.ResourceId == canonicalId)
            .OrderBy(entry => entry.PermissionName)
            .ThenBy(entry => entry.Id)
            .ToListAsync(effective);
        return candidates.FindAll(entry =>
            string.Equals(entry.TenantId, canonicalTenantId, StringComparison.Ordinal) &&
            string.Equals(entry.ResourceType, canonicalType, StringComparison.Ordinal) &&
            string.Equals(entry.ResourceId, canonicalId, StringComparison.Ordinal) &&
            IsCanonicalRow(entry));
    }

    public async Task<ResourceAclEntry?> FindAsync(
        TenantId tenantId,
        ResourceRef resource,
        PermissionName permissionName,
        SubjectRef subject,
        CancellationToken cancellationToken = default)
    {
        using var linked = UnitOfWorkExecutionContext.CombineWithCurrent(cancellationToken, out var effective);
        var canonicalTenantId = tenantId.RequireValue();
        var canonicalType = resource.Type.RequireValue();
        var canonicalId = resource.Id.RequireValue();
        var canonicalPermissionName = permissionName.RequireValue();
        var canonicalSubjectKey = subject.CanonicalKey;

        var matches = await GetQueryable()
            .Where(entry => entry.TenantId == canonicalTenantId &&
                            entry.ResourceType == canonicalType &&
                            entry.ResourceId == canonicalId &&
                            entry.PermissionName == canonicalPermissionName &&
                            entry.SubjectKind == subject.Kind &&
                            entry.SubjectKey == canonicalSubjectKey)
            .OrderBy(entry => entry.Id)
            .ToListAsync(effective);
        return matches.FirstOrDefault(entry =>
            string.Equals(entry.TenantId, canonicalTenantId, StringComparison.Ordinal) &&
            string.Equals(entry.ResourceType, canonicalType, StringComparison.Ordinal) &&
            string.Equals(entry.ResourceId, canonicalId, StringComparison.Ordinal) &&
            string.Equals(entry.PermissionName, canonicalPermissionName, StringComparison.Ordinal) &&
            string.Equals(entry.SubjectKey, canonicalSubjectKey, StringComparison.Ordinal) &&
            IsCanonicalRow(entry));
    }

    public async Task<int> DeleteForResourceAsync(
        TenantId tenantId,
        ResourceRef resource,
        CancellationToken cancellationToken = default)
    {
        using var linked = UnitOfWorkExecutionContext.CombineWithCurrent(cancellationToken, out var effective);
        var canonicalTenantId = tenantId.RequireValue();
        var canonicalType = resource.Type.RequireValue();
        var canonicalId = resource.Id.RequireValue();

        var candidates = await GetQueryable()
            .Where(entry => entry.TenantId == canonicalTenantId &&
                            entry.ResourceType == canonicalType &&
                            entry.ResourceId == canonicalId)
            .ToListAsync(effective);

        // Cleanup also removes rows whose subject columns are noncanonical: they are addressed
        // by the tenant/resource identity columns, not by their subject, so deletion stays safe.
        var matches = candidates.FindAll(entry =>
            string.Equals(entry.TenantId, canonicalTenantId, StringComparison.Ordinal) &&
            string.Equals(entry.ResourceType, canonicalType, StringComparison.Ordinal) &&
            string.Equals(entry.ResourceId, canonicalId, StringComparison.Ordinal));
        if (matches.Count == 0)
        {
            return 0;
        }

        await DeleteRangeAsync(matches, cancellationToken);
        return matches.Count;
    }

    // Database collations can match extra rows. Ordinal comparison decides identity, and only
    // rows whose stored identity columns already round-trip through the canonical parsers are
    // visible to both evaluation and revocation.
    private static bool IsCanonicalRow(ResourceAclEntry entry)
        => ResourceAclCanonicality.IsCanonical(
            entry.TenantId,
            entry.ResourceType,
            entry.ResourceId,
            entry.PermissionName,
            entry.SubjectKind,
            entry.SubjectKey,
            entry.Effect);
}
