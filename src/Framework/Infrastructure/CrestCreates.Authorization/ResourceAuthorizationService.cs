using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.Core.Abstractions.Identity;
using CrestCreates.Domain.Shared.Permissions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CrestCreates.Authorization;

/// <summary>
/// The single L2 evaluator. Reads only the execution frame for identity and the frozen
/// <see cref="ResourceAuthorizationRegistry"/> for resource facts; it never parses claims, never
/// reads an ACL table directly and never widens an L1 denial. Decision priority: super-admin
/// bypass, tenant binding, action permission, then the declared data scope mode. Acl and Policy
/// modes deny until a matching store row or registered policy exists (fail-closed).
/// </summary>
public sealed class ResourceAuthorizationService : IResourceAuthorizationService
{
    private readonly IExecutionFrameAccessor _frameAccessor;
    private readonly ResourceAuthorizationRegistry _registry;
    private readonly IServiceProvider _serviceProvider;
    private readonly IPermissionDecisionAuditSink _decisionAuditSink;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<ResourceAuthorizationService> _logger;

    public ResourceAuthorizationService(
        IExecutionFrameAccessor frameAccessor,
        ResourceAuthorizationRegistry registry,
        IServiceProvider serviceProvider,
        IPermissionDecisionAuditSink decisionAuditSink,
        TimeProvider timeProvider,
        ILogger<ResourceAuthorizationService> logger)
    {
        _frameAccessor = frameAccessor;
        _registry = registry;
        _serviceProvider = serviceProvider;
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
            request.Permission, request.TenantId, request.Resource, cancellationToken).ConfigureAwait(false);
        await RecordSingleDecisionAsync(result, request.Permission, request.Resource).ConfigureAwait(false);
        return result;
    }

    public async Task<IReadOnlyList<ResourceAuthorizationResult>> AuthorizeManyAsync(
        ResourceAuthorizationBatchRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var results = new ResourceAuthorizationResult[request.Resources.Count];
        var anyDenied = false;
        var anyBypass = false;

        for (var index = 0; index < results.Length; index++)
        {
            results[index] = await EvaluateAsync(
                request.Permission, request.TenantId, request.Resources[index], cancellationToken).ConfigureAwait(false);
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

        return results;
    }

    private async Task<ResourceAuthorizationResult> EvaluateAsync(
        PermissionName permission,
        TenantId? resourceTenantId,
        ResourceRef resource,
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
            // The ACL store lands with R2 and registered policies with R3: until then the modes
            // deny by default, never allow.
            ResourceDataScopeMode.Acl => ResourceAuthorizationResult.Deny(
                ResourceAuthorizationDecisionCode.DeniedByAcl),
            ResourceDataScopeMode.Policy => ResourceAuthorizationResult.Deny(
                ResourceAuthorizationDecisionCode.DeniedByPolicy),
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

    // Decision audit is observability: a sink failure must never flip a decision.
    private async Task RecordSingleDecisionAsync(
        ResourceAuthorizationResult result,
        PermissionName permission,
        ResourceRef resource)
    {
        if (result.IsAllowed && result.Code != ResourceAuthorizationDecisionCode.SuperAdminBypass)
        {
            return;
        }

        await RecordAsync(
            result.Code == ResourceAuthorizationDecisionCode.SuperAdminBypass
                ? PermissionDecisionKind.SuperAdminBypass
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
