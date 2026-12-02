using CrestCreates.Authorization.Abstractions;
using CrestCreates.Domain.Repositories.Permission;
using CrestCreates.Domain.Shared.Permissions;

namespace CrestCreates.Authorization;

public class PermissionGrantPurgeService : IPermissionGrantPurgeService
{
    private readonly IPermissionGrantRepository _permissionGrantRepository;
    private readonly PermissionEvaluationCache _evaluationCache;

    public PermissionGrantPurgeService(
        IPermissionGrantRepository permissionGrantRepository,
        PermissionEvaluationCache evaluationCache)
    {
        _permissionGrantRepository = permissionGrantRepository;
        _evaluationCache = evaluationCache;
    }

    public async Task<int> PurgeSubjectAsync(
        SubjectRef subject,
        CancellationToken cancellationToken = default)
    {
        if (subject.IsEmpty)
        {
            return 0;
        }

        var grants = await _permissionGrantRepository.GetListBySubjectAsync(subject, cancellationToken);
        if (grants.Count == 0)
        {
            return 0;
        }

        await _permissionGrantRepository.DeleteRangeAsync(grants, cancellationToken);
        _evaluationCache.InvalidateAll();
        return grants.Count;
    }

    public Task<int> PurgeRoleAsync(RoleId roleId, CancellationToken cancellationToken = default)
        => roleId.IsEmpty
            ? Task.FromResult(0)
            : PurgeSubjectAsync(SubjectRef.ForRole(roleId), cancellationToken);

    public async Task<int> PurgeTenantAsync(TenantId tenantId, CancellationToken cancellationToken = default)
    {
        if (tenantId.IsEmpty)
        {
            return 0;
        }

        var grants = await _permissionGrantRepository.GetListByTenantIdAsync(tenantId, cancellationToken);
        if (grants.Count == 0)
        {
            return 0;
        }

        await _permissionGrantRepository.DeleteRangeAsync(grants, cancellationToken);
        _evaluationCache.InvalidateAll();
        return grants.Count;
    }
}
