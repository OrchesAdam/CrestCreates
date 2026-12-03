using System.Globalization;
using System.Text;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.Core.Abstractions.Identity;
using CrestCreates.Domain.Permission;
using CrestCreates.Domain.Repositories.Permission;
using CrestCreates.Domain.Shared.Permissions;

namespace CrestCreates.Authorization;

public class PermissionGrantManager : IPermissionGrantManager
{
    private readonly IPermissionGrantRepository _permissionGrantRepository;
    private readonly IPermissionGrantStore _permissionGrantStore;
    private readonly TenantPermissionScopeValidator _tenantPermissionScopeValidator;
    private readonly IPermissionDefinitionManager _permissionDefinitions;
    private readonly IPermissionGrantAuditSink _auditSink;
    private readonly ICurrentUser _currentUser;
    private readonly TimeProvider _timeProvider;
    private readonly PermissionEvaluationCache _evaluationCache;

    public PermissionGrantManager(
        IPermissionGrantRepository permissionGrantRepository,
        IPermissionGrantStore permissionGrantStore,
        TenantPermissionScopeValidator tenantPermissionScopeValidator,
        IPermissionDefinitionManager permissionDefinitions,
        IPermissionGrantAuditSink auditSink,
        ICurrentUser currentUser,
        TimeProvider timeProvider,
        PermissionEvaluationCache evaluationCache)
    {
        _permissionGrantRepository = permissionGrantRepository;
        _permissionGrantStore = permissionGrantStore;
        _tenantPermissionScopeValidator = tenantPermissionScopeValidator;
        _permissionDefinitions = permissionDefinitions;
        _auditSink = auditSink;
        _currentUser = currentUser;
        _timeProvider = timeProvider;
        _evaluationCache = evaluationCache;
    }

    public async Task GrantAsync(PermissionGrantInfo grant, CancellationToken cancellationToken = default)
    {
        ValidateDefinition(grant);
        var scopeValidation = await EnsureScopeAllowedAsync(grant, "授予", cancellationToken);

        var existingGrant = await _permissionGrantRepository.FindAsync(
            grant.PermissionName,
            grant.Subject,
            grant.Scope,
            grant.TenantId,
            cancellationToken);

        var utcNow = _timeProvider.GetUtcNow();
        if (existingGrant != null && IsActive(existingGrant, utcNow.UtcDateTime))
        {
            return;
        }

        if (existingGrant != null)
        {
            // An expired row must not shadow the new grant; the expiry is replaced in place so the
            // unique index identity stays stable.
            existingGrant.ExpiresAt = grant.ExpiresAt;
            await _permissionGrantRepository.UpdateAsync(existingGrant, cancellationToken);
        }
        else
        {
            await _permissionGrantRepository.InsertAsync(
                new PermissionGrant(
                    Guid.NewGuid(),
                    grant.PermissionName,
                    grant.Subject,
                    grant.Scope,
                    grant.TenantId,
                    grant.ExpiresAt),
                cancellationToken);
        }

        // Local writes invalidate evaluated sets immediately; audit delivery must not gate that.
        _evaluationCache.InvalidateAll();

        await _auditSink.RecordAsync(
            BuildAuditEvent(PermissionGrantAuditEventType.Granted, grant, scopeValidation, utcNow),
            cancellationToken);
    }

    public async Task RevokeAsync(PermissionGrantInfo grant, CancellationToken cancellationToken = default)
    {
        var scopeValidation = await EnsureScopeAllowedAsync(grant, "撤销", cancellationToken);

        var existingGrant = await _permissionGrantRepository.FindAsync(
            grant.PermissionName,
            grant.Subject,
            grant.Scope,
            grant.TenantId,
            cancellationToken);

        if (existingGrant == null)
        {
            return;
        }

        await _permissionGrantRepository.DeleteAsync(existingGrant, cancellationToken);
        _evaluationCache.InvalidateAll();
        await _auditSink.RecordAsync(
            BuildAuditEvent(
                PermissionGrantAuditEventType.Revoked,
                grant,
                scopeValidation,
                _timeProvider.GetUtcNow()),
            cancellationToken);
    }

    public Task<IReadOnlyList<PermissionGrantInfo>> GetGrantsAsync(
        SubjectRef subject,
        CancellationToken cancellationToken = default)
    {
        if (subject.IsEmpty)
        {
            return Task.FromResult<IReadOnlyList<PermissionGrantInfo>>(Array.Empty<PermissionGrantInfo>());
        }

        return _permissionGrantStore.GetGrantsAsync(subject, cancellationToken);
    }

    public Task<IReadOnlyList<PermissionName>> GetEffectivePermissionsAsync(
        SubjectId subjectId,
        IReadOnlyCollection<RoleId> roleIds,
        TenantId? tenantId,
        CancellationToken cancellationToken = default)
        => GetEffectivePermissionsCoreAsync(subjectId, roleIds, null, tenantId, cancellationToken);

    public Task<IReadOnlyList<PermissionName>> GetEffectivePermissionsAsync(
        SubjectId subjectId,
        IReadOnlyCollection<ProviderRoleKey> providerRoleKeys,
        TenantId? tenantId,
        CancellationToken cancellationToken = default)
        => GetEffectivePermissionsCoreAsync(subjectId, Array.Empty<RoleId>(), providerRoleKeys, tenantId, cancellationToken);

    private async Task<IReadOnlyList<PermissionName>> GetEffectivePermissionsCoreAsync(
        SubjectId subjectId,
        IReadOnlyCollection<RoleId> roleIds,
        IReadOnlyCollection<ProviderRoleKey>? providerRoleKeys,
        TenantId? tenantId,
        CancellationToken cancellationToken)
    {
        if (subjectId.IsEmpty)
        {
            return Array.Empty<PermissionName>();
        }

        var cacheKey = BuildEvaluationCacheKey(subjectId, roleIds, providerRoleKeys, tenantId);
        var epoch = _evaluationCache.Epoch;
        var utcNow = _timeProvider.GetUtcNow();

        if (_evaluationCache.TryGet(epoch, cacheKey, utcNow, out var cached))
        {
            return cached;
        }

        var grants = new List<PermissionGrantInfo>();

        // Authentication-provider subjects are evaluated exclusively through their provider role
        // keys; identity (user and role) grants are not read on this path.
        if (providerRoleKeys is null)
        {
            grants.AddRange(await _permissionGrantStore.GetGrantsAsync(
                SubjectRef.ForUser(subjectId), cancellationToken));

            foreach (var roleId in roleIds.Distinct())
            {
                grants.AddRange(await _permissionGrantStore.GetGrantsAsync(
                    SubjectRef.ForRole(roleId), cancellationToken));
            }
        }
        else
        {
            foreach (var providerRoleKey in providerRoleKeys.Distinct())
            {
                grants.AddRange(await _permissionGrantStore.GetGrantsAsync(
                    SubjectRef.ForProviderRole(providerRoleKey), cancellationToken));
            }
        }

        // A grant can expire while the directory reads are in flight.
        utcNow = _timeProvider.GetUtcNow();
        var entryExpiresAt = utcNow + PermissionEvaluationCache.DefaultEntryLifetime;
        var permissions = new HashSet<PermissionName>();
        foreach (var grant in grants)
        {
            if (!PermissionGrantScopeMatcher.Matches(grant, tenantId) ||
                grant.ExpiresAt <= utcNow.UtcDateTime)
            {
                continue;
            }

            permissions.Add(grant.PermissionName);
            if (grant.ExpiresAt is { } expiresAt)
            {
                var expiryInstant = new DateTimeOffset(DateTime.SpecifyKind(expiresAt, DateTimeKind.Utc));
                if (expiryInstant < entryExpiresAt)
                {
                    entryExpiresAt = expiryInstant;
                }
            }
        }

        var result = Array.AsReadOnly(permissions
            .OrderBy(permissionName => permissionName.Value, StringComparer.Ordinal)
            .ToArray());
        _evaluationCache.Set(epoch, cacheKey, result, utcNow, entryExpiresAt);
        return result;
    }

    private static string BuildEvaluationCacheKey(
        SubjectId subjectId,
        IReadOnlyCollection<RoleId> roleIds,
        IReadOnlyCollection<ProviderRoleKey>? providerRoleKeys,
        TenantId? tenantId)
    {
        var builder = new StringBuilder();
        AppendKeyPart(builder, tenantId?.Value ?? string.Empty);
        AppendKeyPart(builder, subjectId.RequireValue());

        if (providerRoleKeys is null)
        {
            builder.Append("|identity");
            foreach (var role in roleIds
                         .Select(roleId => roleId.ToString())
                         .Distinct(StringComparer.Ordinal)
                         .OrderBy(value => value, StringComparer.Ordinal))
            {
                AppendKeyPart(builder, role);
            }
        }
        else
        {
            builder.Append("|provider");
            foreach (var key in providerRoleKeys
                         .Select(providerRoleKey => providerRoleKey.ToString())
                         .Distinct(StringComparer.Ordinal)
                         .OrderBy(value => value, StringComparer.Ordinal))
            {
                AppendKeyPart(builder, key);
            }
        }

        return builder.ToString();
    }

    private static void AppendKeyPart(StringBuilder builder, string value)
        => builder.Append(value.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(value);

    /// <summary>
    /// Grant-only write validation: the permission name must exist in the frozen catalog and the
    /// target scope must be assignable for that definition. Revocation deliberately skips the
    /// catalog check so stale rows can always be cleaned up.
    /// </summary>
    private void ValidateDefinition(PermissionGrantInfo grant)
    {
        var permissionName = grant.PermissionName;
        if (permissionName.Value is not { } value || !_permissionDefinitions.Contains(permissionName))
        {
            throw PermissionGrantValidationException.NotDefined(permissionName);
        }

        var definition = _permissionDefinitions.GetOrNull(value);
        var assignableScopes = definition?.AssignableScopes ?? PermissionAssignableScopes.Both;
        var assignable = grant.Scope switch
        {
            PermissionGrantScope.Global => assignableScopes is PermissionAssignableScopes.Both or PermissionAssignableScopes.HostOnly,
            PermissionGrantScope.Tenant => assignableScopes is PermissionAssignableScopes.Both or PermissionAssignableScopes.Tenant,
            _ => false
        };

        if (!assignable)
        {
            throw PermissionGrantValidationException.ScopeNotAssignable(
                permissionName,
                assignableScopes.ToString(),
                grant.Scope.ToString());
        }

        if (grant.ExpiresAt is { } expiry)
        {
            if (expiry.Kind != DateTimeKind.Utc || expiry <= _timeProvider.GetUtcNow().UtcDateTime)
            {
                throw PermissionGrantValidationException.InvalidExpiry(permissionName);
            }
        }
    }

    private static bool IsActive(PermissionGrant grant, DateTime utcNow)
        => grant.ExpiresAt is null || grant.ExpiresAt > utcNow;

    private PermissionGrantAuditEvent BuildAuditEvent(
        PermissionGrantAuditEventType eventType,
        PermissionGrantInfo grant,
        TenantPermissionScopeValidationResult scopeValidation,
        DateTimeOffset occurredAt)
        => new()
        {
            EventType = eventType,
            PermissionName = grant.PermissionName,
            Subject = grant.Subject,
            Scope = grant.Scope,
            TenantId = grant.TenantId,
            ActorSubjectId = SubjectId.From(_currentUser.Id),
            IsSuperAdminOverride = scopeValidation.IsSuperAdminOverride,
            OccurredAt = occurredAt
        };

    private async Task<TenantPermissionScopeValidationResult> EnsureScopeAllowedAsync(
        PermissionGrantInfo grant,
        string operation,
        CancellationToken cancellationToken)
    {
        var validationResult = await _tenantPermissionScopeValidator.ValidateAsync(grant, cancellationToken);
        if (!validationResult.IsAllowed)
        {
            throw new InvalidOperationException($"权限{operation}被拒绝: {validationResult.FailureReason}");
        }

        return validationResult;
    }
}
