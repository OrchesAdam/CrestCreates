using CrestCreates.Authorization.Abstractions;
using CrestCreates.Core.Abstractions.Identity;
using CrestCreates.Domain.Repositories.Permission;
using CrestCreates.Domain.Shared.Permissions;

namespace CrestCreates.Authorization;

public class PermissionGrantStore : IPermissionGrantStore
{
    private readonly IPermissionGrantRepository _permissionGrantRepository;
    private readonly TimeProvider _timeProvider;

    public PermissionGrantStore(
        IPermissionGrantRepository permissionGrantRepository,
        TimeProvider timeProvider)
    {
        _permissionGrantRepository = permissionGrantRepository;
        _timeProvider = timeProvider;
    }

    public async Task<IReadOnlyList<PermissionGrantInfo>> GetGrantsAsync(
        SubjectRef subject,
        CancellationToken cancellationToken = default)
    {
        if (subject.IsEmpty)
        {
            return Array.Empty<PermissionGrantInfo>();
        }

        var utcNow = _timeProvider.GetUtcNow();
        var grants = await _permissionGrantRepository.GetListBySubjectAsync(subject, cancellationToken);
        return grants
            .Where(grant => IsActive(grant, utcNow))
            .Select(MapToGrantInfo)
            .ToArray();
    }

    public async Task<IReadOnlyList<PermissionName>> GetGrantedPermissionsAsync(
        SubjectRef subject,
        TenantId? tenantId,
        CancellationToken cancellationToken = default)
    {
        var grants = await GetGrantsAsync(subject, cancellationToken);

        return grants
            .Where(grant => PermissionGrantScopeMatcher.Matches(grant, tenantId))
            .Select(grant => grant.PermissionName)
            .Distinct()
            .OrderBy(permissionName => permissionName.Value, StringComparer.Ordinal)
            .ToArray();
    }

    private static bool IsActive(Domain.Permission.PermissionGrant grant, DateTimeOffset utcNow)
        => grant.ExpiresAt is null || grant.ExpiresAt > utcNow.UtcDateTime;

    private static PermissionGrantInfo MapToGrantInfo(Domain.Permission.PermissionGrant grant)
    {
        return new PermissionGrantInfo
        {
            PermissionName = new PermissionName(grant.PermissionName),
            Subject = SubjectRef.Parse(grant.ProviderType, grant.ProviderKey),
            Scope = grant.Scope,
            TenantId = TenantId.From(grant.TenantId),
            ExpiresAt = grant.ExpiresAt
        };
    }
}
