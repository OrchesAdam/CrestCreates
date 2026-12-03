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

public class PermissionGrantRepository : EfCoreRepositoryBase<PermissionGrant, Guid>, IPermissionGrantRepository
{
    public PermissionGrantRepository(
        IDataBaseContext dbContext,
        ICurrentTenant currentTenant,
        DataFilterState dataFilterState)
        : base(dbContext, currentTenant, dataFilterState)
    {
    }

    public async Task<List<PermissionGrant>> GetListBySubjectAsync(
        SubjectRef subject,
        CancellationToken cancellationToken = default)
    {
        using var linked = UnitOfWorkExecutionContext.CombineWithCurrent(cancellationToken, out var effective);
        var canonicalProviderKey = subject.CanonicalKey;
        var candidates = await GetQueryable()
            .Where(grant => grant.ProviderType == subject.Kind && grant.ProviderKey == canonicalProviderKey)
            .OrderBy(grant => grant.PermissionName)
            .ToListAsync(effective);
        return candidates.FindAll(grant =>
            HasProviderKey(grant, canonicalProviderKey) && IsCanonicalRow(grant));
    }

    public async Task<PermissionGrant?> FindAsync(
        PermissionName permissionName,
        SubjectRef subject,
        PermissionGrantScope scope,
        TenantId? tenantId,
        CancellationToken cancellationToken = default)
    {
        using var linked = UnitOfWorkExecutionContext.CombineWithCurrent(cancellationToken, out var effective);
        var canonicalPermissionName = permissionName.RequireValue();
        var canonicalProviderKey = subject.CanonicalKey;
        var canonicalTenantId = scope == PermissionGrantScope.Global ? null : tenantId?.Value;

        var query = GetQueryable()
            .Where(grant => grant.ProviderType == subject.Kind &&
                            grant.ProviderKey == canonicalProviderKey &&
                            grant.PermissionName == canonicalPermissionName &&
                            grant.Scope == scope);

        query = canonicalTenantId is null
            ? query.Where(grant => grant.TenantId == null || grant.TenantId == string.Empty)
            : query.Where(grant => grant.TenantId == canonicalTenantId);

        var matches = await query.OrderBy(grant => grant.Id).ToListAsync(effective);
        return matches.FirstOrDefault(grant =>
            string.Equals(grant.PermissionName, canonicalPermissionName, StringComparison.Ordinal) &&
            HasProviderKey(grant, canonicalProviderKey) &&
            (canonicalTenantId is null || string.Equals(grant.TenantId, canonicalTenantId, StringComparison.Ordinal)) &&
            IsCanonicalRow(grant));
    }

    public async Task<List<PermissionGrant>> GetListByTenantIdAsync(
        TenantId tenantId,
        CancellationToken cancellationToken = default)
    {
        using var linked = UnitOfWorkExecutionContext.CombineWithCurrent(cancellationToken, out var effective);
        var canonicalTenantId = tenantId.RequireValue();
        var candidates = await GetQueryable()
            .Where(grant => grant.TenantId == canonicalTenantId)
            .OrderBy(grant => grant.PermissionName)
            .ToListAsync(effective);
        return candidates.FindAll(grant =>
            string.Equals(grant.TenantId, canonicalTenantId, StringComparison.Ordinal) &&
            IsCanonicalRow(grant));
    }

    // Database collations can match extra rows. Ordinal comparison decides identity, and only
    // rows whose stored identity columns already round-trip through the canonical parsers are
    // visible to both evaluation and revocation.
    private static bool HasProviderKey(PermissionGrant grant, string canonicalProviderKey)
        => string.Equals(grant.ProviderKey, canonicalProviderKey, StringComparison.Ordinal);

    private static bool IsCanonicalRow(PermissionGrant grant)
        => PermissionGrantCanonicality.IsCanonical(
            grant.ProviderType,
            grant.ProviderKey,
            grant.PermissionName,
            grant.Scope,
            grant.TenantId);
}
