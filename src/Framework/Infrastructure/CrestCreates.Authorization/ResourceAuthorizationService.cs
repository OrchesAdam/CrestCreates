using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.Core.Abstractions.Identity;
using CrestCreates.Domain.Shared.Permissions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CrestCreates.Authorization;

/// <summary>
/// The single L2 evaluator. Reads only the execution frame for identity, the frozen
/// <see cref="ResourceAuthorizationRegistry"/> for resource facts, the
/// <see cref="IResourceAclStore"/> for Acl-mode rows and the DI-resolved policies plus attribute
/// provider for Policy mode; it never parses claims, never widens an L1 denial. Decision priority:
/// super-admin bypass, tenant binding, action permission, then the declared data scope mode. Acl
/// mode denies without a bound tenant and without a matching allow row; a matching user deny
/// always wins. Store failures propagate (fail-closed). Policy mode denies when no policy is
/// registered for the permission, denies on any policy denial and turns policy/attribute-provider
/// exceptions — and cancellations that are not the caller's — into <c>PolicyError</c> denials.
/// </summary>
public sealed class ResourceAuthorizationService : IResourceAuthorizationService
{
    private readonly IExecutionFrameAccessor _frameAccessor;
    private readonly ResourceAuthorizationRegistry _registry;
    private readonly IServiceProvider _serviceProvider;
    private readonly IResourceAclStore _aclStore;
    private readonly IPermissionDecisionAuditSink _decisionAuditSink;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<ResourceAuthorizationService> _logger;

    public ResourceAuthorizationService(
        IExecutionFrameAccessor frameAccessor,
        ResourceAuthorizationRegistry registry,
        IServiceProvider serviceProvider,
        IResourceAclStore aclStore,
        IPermissionDecisionAuditSink decisionAuditSink,
        TimeProvider timeProvider,
        ILogger<ResourceAuthorizationService> logger)
    {
        _frameAccessor = frameAccessor;
        _registry = registry;
        _serviceProvider = serviceProvider;
        _aclStore = aclStore;
        _decisionAuditSink = decisionAuditSink;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public async Task<ResourceAuthorizationResult> AuthorizeAsync(
        ResourceAuthorizationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var result = await EvaluateAsync(
            request.Permission, request.TenantId, request.Resource, aclPrefetch: null, cancellationToken)
            .ConfigureAwait(false);
        await RecordSingleDecisionAsync(result, request.Permission, request.Resource).ConfigureAwait(false);
        return result;
    }

    public async Task<IReadOnlyList<ResourceAuthorizationResult>> AuthorizeManyAsync(
        ResourceAuthorizationBatchRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var aclPrefetch = await PrefetchAclEntriesAsync(request, cancellationToken).ConfigureAwait(false);
        var results = new ResourceAuthorizationResult[request.Resources.Count];
        var anyDenied = false;
        var anyBypass = false;

        for (var index = 0; index < results.Length; index++)
        {
            results[index] = await EvaluateAsync(
                request.Permission, request.TenantId, request.Resources[index], aclPrefetch, cancellationToken)
                .ConfigureAwait(false);
            anyDenied |= !results[index].IsAllowed;
            anyBypass |= results[index].Code == ResourceAuthorizationDecisionCode.SuperAdminBypass;
        }

        if (anyBypass)
        {
            await RecordBatchDecisionAsync(
                PermissionDecisionKind.SuperAdminBypass,
                request.Permission,
                ResourceAuthorizationDecisionCode.SuperAdminBypass).ConfigureAwait(false);
        }
        else if (anyDenied)
        {
            await RecordBatchDecisionAsync(
                PermissionDecisionKind.Denied, request.Permission, decisionCode: null).ConfigureAwait(false);
        }
        else if (_frameAccessor.Frame?.SystemSubject is not null)
        {
            await RecordBatchDecisionAsync(
                PermissionDecisionKind.SystemSubjectGranted, request.Permission, decisionCode: null).ConfigureAwait(false);
        }

        return results;
    }

    /// <summary>
    /// One store query per resource-type group feeds the whole batch. Only resources that can
    /// actually reach the Acl branch are prefetched; keys are full resource references (type and
    /// id), so ids shared across types never collide. A missing key means "no rows" for that
    /// resource, never "query again".
    /// </summary>
    private async Task<IReadOnlyDictionary<ResourceRef, IReadOnlyList<ResourceAclRecord>>?> PrefetchAclEntriesAsync(
        ResourceAuthorizationBatchRequest request,
        CancellationToken cancellationToken)
    {
        var frame = _frameAccessor.Frame;
        if (frame is null || !frame.IsAuthenticated || frame.IsSuperAdmin ||
            frame.TenantId is not { } tenantId || !frame.IsGranted(request.Permission) ||
            request.TenantId != frame.TenantId)
        {
            return null;
        }

        Dictionary<ResourceTypeRef, List<ResourceId>>? groups = null;
        foreach (var resource in request.Resources)
        {
            var definition = _registry.Find(resource.Type);
            if (definition is null || definition.ScopeMode != ResourceDataScopeMode.Acl)
            {
                continue;
            }

            groups ??= new Dictionary<ResourceTypeRef, List<ResourceId>>();
            if (!groups.TryGetValue(resource.Type, out var ids))
            {
                groups[resource.Type] = ids = new List<ResourceId>();
            }

            if (!ids.Contains(resource.Id))
            {
                ids.Add(resource.Id);
            }
        }

        if (groups is null)
        {
            return null;
        }

        var prefetch = new Dictionary<ResourceRef, IReadOnlyList<ResourceAclRecord>>();
        foreach (var (resourceType, resourceIds) in groups)
        {
            var entries = await _aclStore.GetEntriesAsync(
                tenantId, resourceType, resourceIds, request.Permission, cancellationToken).ConfigureAwait(false);
            foreach (var entry in entries)
            {
                if (!prefetch.TryGetValue(entry.Resource, out var rows))
                {
                    prefetch[entry.Resource] = rows = new List<ResourceAclRecord>();
                }

                ((List<ResourceAclRecord>)rows).Add(entry);
            }
        }

        return prefetch;
    }

    private async Task<ResourceAuthorizationResult> EvaluateAsync(
        PermissionName permission,
        TenantId? resourceTenantId,
        ResourceRef resource,
        IReadOnlyDictionary<ResourceRef, IReadOnlyList<ResourceAclRecord>>? aclPrefetch,
        CancellationToken cancellationToken)
    {
        var frame = _frameAccessor.Frame;

        if (frame is null || !frame.IsAuthenticated)
        {
            return ResourceAuthorizationResult.Deny(
                ResourceAuthorizationDecisionCode.DeniedNotAuthenticated);
        }

        if (frame.IsSuperAdmin)
        {
            return ResourceAuthorizationResult.SuperAdminBypass;
        }

        var definition = _registry.Find(resource.Type);
        if (definition is null)
        {
            return ResourceAuthorizationResult.Deny(
                ResourceAuthorizationDecisionCode.DeniedResourceTypeNotRegistered);
        }

        if (resourceTenantId != frame.TenantId)
        {
            return ResourceAuthorizationResult.Deny(
                ResourceAuthorizationDecisionCode.DeniedTenantMismatch);
        }

        if (!frame.IsGranted(permission))
        {
            return ResourceAuthorizationResult.Deny(
                ResourceAuthorizationDecisionCode.DeniedPermission);
        }

        return definition.ScopeMode switch
        {
            ResourceDataScopeMode.Tenant => ResourceAuthorizationResult.Allowed,
            ResourceDataScopeMode.Owner => await EvaluateOwnerAsync(
                frame, definition, resource, cancellationToken).ConfigureAwait(false),
            ResourceDataScopeMode.Acl => await EvaluateAclAsync(
                frame, resource, permission, aclPrefetch, cancellationToken).ConfigureAwait(false),
            ResourceDataScopeMode.Policy => await EvaluatePolicyAsync(
                frame, definition, resource, permission, cancellationToken).ConfigureAwait(false),
            _ => throw new InvalidOperationException(
                $"Unsupported resource data scope mode '{definition.ScopeMode}'.")
        };
    }

    private async Task<ResourceAuthorizationResult> EvaluateOwnerAsync(
        ExecutionFrame frame,
        ResourceAuthorizationDefinition definition,
        ResourceRef resource,
        CancellationToken cancellationToken)
    {
        if (frame.SubjectId is not { } subjectId)
        {
            return ResourceAuthorizationResult.Deny(
                ResourceAuthorizationDecisionCode.DeniedOwnerMismatch);
        }

        var ownerProvider = (IResourceOwnerProvider)_serviceProvider.GetRequiredService(
            definition.OwnerProviderType!);
        var owner = await ownerProvider.FindOwnerAsync(resource, cancellationToken).ConfigureAwait(false);

        return owner is { } ownerId && ownerId == subjectId
            ? ResourceAuthorizationResult.Allowed
            : ResourceAuthorizationResult.Deny(ResourceAuthorizationDecisionCode.DeniedOwnerMismatch);
    }

    private async Task<ResourceAuthorizationResult> EvaluateAclAsync(
        ExecutionFrame frame,
        ResourceRef resource,
        PermissionName permission,
        IReadOnlyDictionary<ResourceRef, IReadOnlyList<ResourceAclRecord>>? aclPrefetch,
        CancellationToken cancellationToken)
    {
        // ACL rows are tenant truth; a host context has no rows to match and denies.
        if (frame.TenantId is not { } tenantId)
        {
            return ResourceAuthorizationResult.Deny(ResourceAuthorizationDecisionCode.DeniedByAcl);
        }

        IReadOnlyList<ResourceAclRecord> entries;
        if (aclPrefetch is null)
        {
            entries = await _aclStore.GetEntriesAsync(
                tenantId, resource.Type, new[] { resource.Id }, permission, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            entries = aclPrefetch.TryGetValue(resource, out var prefetched)
                ? prefetched
                : Array.Empty<ResourceAclRecord>();
        }

        return EvaluateAclEntries(frame, entries);
    }

    private static ResourceAuthorizationResult EvaluateAclEntries(
        ExecutionFrame frame,
        IReadOnlyList<ResourceAclRecord> entries)
    {
        var anyAllow = false;
        foreach (var entry in entries)
        {
            var matches = entry.Subject.Kind switch
            {
                PermissionGrantProviderType.User =>
                    frame.AuthenticationProvider is null &&
                    frame.SubjectId is { } subjectId && entry.Subject.UserSubject == subjectId,
                PermissionGrantProviderType.Role => frame.RoleIds.Contains(entry.Subject.Role),
                PermissionGrantProviderType.AuthenticationProviderRole =>
                    frame.ProviderRoleKeys.Contains(entry.Subject.ProviderRole),
                _ => false
            };
            if (!matches)
            {
                continue;
            }

            // Deny is user-only by construction, and a matching deny beats any allow row
            // regardless of row enumeration order.
            if (entry.Effect == ResourceAclEffect.Deny)
            {
                return ResourceAuthorizationResult.Deny(ResourceAuthorizationDecisionCode.DeniedByAcl);
            }

            anyAllow = true;
        }

        return anyAllow
            ? ResourceAuthorizationResult.Allowed
            : ResourceAuthorizationResult.Deny(ResourceAuthorizationDecisionCode.DeniedByAcl);
    }

    /// <summary>
    /// Policy mode: registered policies for exactly this (resource type, permission) pair decide;
    /// no registration means no allow path. The declared attribute provider supplies the typed
    /// snapshot once per evaluation. Policy denial wins over allows, and evaluation failures —
    /// policy or attribute-provider exceptions and cancellations the caller did not request —
    /// become fail-closed <c>PolicyError</c> denials. Caller cancellation always propagates.
    /// </summary>
    private async Task<ResourceAuthorizationResult> EvaluatePolicyAsync(
        ExecutionFrame frame,
        ResourceAuthorizationDefinition definition,
        ResourceRef resource,
        PermissionName permission,
        CancellationToken cancellationToken)
    {
        var canonicalPermission = permission.RequireValue();
        List<ResourcePolicyRegistration>? registrations = null;
        foreach (var registration in definition.Policies)
        {
            if (string.Equals(registration.Permission.RequireValue(), canonicalPermission, StringComparison.Ordinal))
            {
                (registrations ??= new List<ResourcePolicyRegistration>()).Add(registration);
            }
        }

        if (registrations is null)
        {
            return ResourceAuthorizationResult.Deny(ResourceAuthorizationDecisionCode.DeniedByPolicy);
        }

        object? snapshot;
        try
        {
            snapshot = definition.AttributeProviderType is { } attributeProviderType
                ? await ((IResourceAttributeProvider)_serviceProvider.GetRequiredService(attributeProviderType))
                    .FindSnapshotAsync(resource, cancellationToken).ConfigureAwait(false)
                : null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            _logger.LogError(
                exception,
                "Resource attribute provider for type '{ResourceType}' failed; denying with PolicyError",
                resource.Type.Value);
            return ResourceAuthorizationResult.Deny(ResourceAuthorizationDecisionCode.PolicyError);
        }

        var policyContext = new ResourcePolicyContext(
            frame.SubjectId,
            frame.TenantId,
            permission,
            resource,
            frame.RoleIds,
            frame.ProviderRoleKeys,
            snapshot);

        var anyAllow = false;
        foreach (var registration in registrations)
        {
            ResourcePolicyVerdict verdict;
            try
            {
                var policy = (IResourceAuthorizationPolicy)_serviceProvider.GetRequiredService(registration.PolicyType);
                verdict = await policy.EvaluateAsync(policyContext, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                _logger.LogError(
                    exception,
                    "Resource policy '{PolicyType}' failed; denying with PolicyError",
                    registration.PolicyType.FullName);
                return ResourceAuthorizationResult.Deny(ResourceAuthorizationDecisionCode.PolicyError);
            }

            switch (verdict)
            {
                case ResourcePolicyVerdict.Deny:
                    // Deny priority: one policy denial beats any number of allows.
                    return ResourceAuthorizationResult.Deny(ResourceAuthorizationDecisionCode.DeniedByPolicy);
                case ResourcePolicyVerdict.Allow:
                    anyAllow = true;
                    break;
                default:
                    _logger.LogError(
                        "Resource policy '{PolicyType}' returned an undefined verdict '{Verdict}'; denying with PolicyError",
                        registration.PolicyType.FullName,
                        verdict);
                    return ResourceAuthorizationResult.Deny(ResourceAuthorizationDecisionCode.PolicyError);
            }
        }

        return anyAllow
            ? ResourceAuthorizationResult.Allowed
            : ResourceAuthorizationResult.Deny(ResourceAuthorizationDecisionCode.DeniedByPolicy);
    }

    // Decision audit is observability: a sink failure must never flip a decision.
    private async Task RecordSingleDecisionAsync(
        ResourceAuthorizationResult result,
        PermissionName permission,
        ResourceRef resource)
    {
        var frame = _frameAccessor.Frame;
        if (result.IsAllowed && result.Code != ResourceAuthorizationDecisionCode.SuperAdminBypass &&
            frame?.SystemSubject is null)
        {
            return;
        }

        await RecordAsync(
            result.Code == ResourceAuthorizationDecisionCode.SuperAdminBypass
                ? PermissionDecisionKind.SuperAdminBypass
                : result.IsAllowed
                    ? PermissionDecisionKind.SystemSubjectGranted
                    : PermissionDecisionKind.Denied,
            permission,
            result.Code,
            resource).ConfigureAwait(false);
    }

    private Task RecordBatchDecisionAsync(
        PermissionDecisionKind kind,
        PermissionName permission,
        ResourceAuthorizationDecisionCode? decisionCode)
        => RecordAsync(kind, permission, decisionCode, resource: null);

    private async Task RecordAsync(
        PermissionDecisionKind kind,
        PermissionName permission,
        ResourceAuthorizationDecisionCode? decisionCode,
        ResourceRef? resource)
    {
        try
        {
            var frame = _frameAccessor.Frame;
            await _decisionAuditSink.RecordAsync(new PermissionDecisionAuditEvent
            {
                Kind = kind,
                PermissionNames = new[] { permission },
                SubjectId = frame?.SubjectId,
                TenantId = frame?.TenantId,
                OccurredAt = _timeProvider.GetUtcNow(),
                Actor = frame?.SystemSubject is not null
                    ? "system"
                    : frame?.IsAuthenticated == true ? "user" : null,
                ActorServiceId = frame?.SystemSubject?.ServiceId,
                ResourceType = resource?.Type,
                ResourceId = resource?.Id,
                ResourceDecisionCode = decisionCode
            }).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            _logger.LogError(
                exception,
                "Permission decision audit sink failed while recording a resource decision ({Kind})",
                kind);
        }
    }
}
