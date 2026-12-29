using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.Core.Abstractions.Identity;
using Microsoft.Extensions.Logging;

namespace CrestCreates.Authorization;

/// <summary>
/// Set-checks the current <see cref="ExecutionFrame"/>. Super-admin bypass is a directory identity
/// fact carried by the frame, never a token claim; every bypass and denial is recorded through
/// <see cref="IPermissionDecisionAuditSink"/>.
/// </summary>
public class PermissionChecker : IPermissionChecker
{
    public const string AuthenticationProviderClaimType = AuthenticationProviderClaimTypes.AuthenticationProvider;

    private readonly IExecutionFrameAccessor _frameAccessor;
    private readonly IPermissionDecisionAuditSink _decisionAuditSink;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<PermissionChecker> _logger;

    public PermissionChecker(
        IExecutionFrameAccessor frameAccessor,
        IPermissionDecisionAuditSink decisionAuditSink,
        TimeProvider timeProvider,
        ILogger<PermissionChecker> logger)
    {
        _frameAccessor = frameAccessor;
        _decisionAuditSink = decisionAuditSink;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public async Task<bool> IsGrantedAsync(PermissionName permissionName)
    {
        var frame = _frameAccessor.Frame;

        if (frame is null || !frame.IsAuthenticated)
        {
            await RecordDecisionAsync(
                PermissionDecisionKind.Denied, frame, new[] { permissionName }).ConfigureAwait(false);
            return false;
        }

        if (frame.IsSuperAdmin)
        {
            await RecordDecisionAsync(
                PermissionDecisionKind.SuperAdminBypass, frame, new[] { permissionName }).ConfigureAwait(false);
            _logger.LogDebug(
                "Permission '{Permission}' granted by super-admin bypass for subject '{SubjectId}'",
                permissionName,
                frame.SubjectId);
            return true;
        }

        var granted = frame.IsGranted(permissionName);
        if (frame.SystemSubject is not null)
        {
            await RecordDecisionAsync(
                granted ? PermissionDecisionKind.SystemSubjectGranted : PermissionDecisionKind.Denied,
                frame,
                new[] { permissionName }).ConfigureAwait(false);
            return granted;
        }

        if (!granted)
        {
            await RecordDecisionAsync(
                PermissionDecisionKind.Denied, frame, new[] { permissionName }).ConfigureAwait(false);
        }

        return granted;
    }

    public async Task<MultiplePermissionGrantResult> IsGrantedAsync(
        IReadOnlyCollection<PermissionName> permissionNames)
    {
        var frame = _frameAccessor.Frame;
        var result = new Dictionary<PermissionName, bool>();

        if (frame is null || !frame.IsAuthenticated)
        {
            foreach (var permissionName in permissionNames)
            {
                result[permissionName] = false;
            }

            await RecordDecisionAsync(PermissionDecisionKind.Denied, frame, permissionNames).ConfigureAwait(false);
            return new MultiplePermissionGrantResult(result);
        }

        if (frame.IsSuperAdmin)
        {
            foreach (var permissionName in permissionNames)
            {
                result[permissionName] = true;
            }

            await RecordDecisionAsync(
                PermissionDecisionKind.SuperAdminBypass, frame, permissionNames).ConfigureAwait(false);
            return new MultiplePermissionGrantResult(result);
        }

        var grantedNames = new List<PermissionName>();
        var denied = new List<PermissionName>();
        foreach (var permissionName in permissionNames)
        {
            var granted = frame.IsGranted(permissionName);
            result[permissionName] = granted;
            if (granted)
            {
                grantedNames.Add(permissionName);
            }
            else
            {
                denied.Add(permissionName);
            }
        }

        if (denied.Count > 0)
        {
            await RecordDecisionAsync(PermissionDecisionKind.Denied, frame, denied).ConfigureAwait(false);
        }

        if (frame.SystemSubject is not null && grantedNames.Count > 0)
        {
            await RecordDecisionAsync(
                PermissionDecisionKind.SystemSubjectGranted, frame, grantedNames).ConfigureAwait(false);
        }

        return new MultiplePermissionGrantResult(result);
    }

    public async Task CheckAsync(PermissionName permissionName)
    {
        if (!await IsGrantedAsync(permissionName).ConfigureAwait(false))
        {
            _logger.LogWarning(
                "Permission '{Permission}' denied for subject '{SubjectId}'",
                permissionName,
                _frameAccessor.Frame?.SubjectId);
            throw new CrestPermissionException(permissionName);
        }
    }

    // Decision audit is observability: a sink failure must never flip a denial or a bypass.
    private async Task RecordDecisionAsync(
        PermissionDecisionKind kind,
        ExecutionFrame? frame,
        IReadOnlyCollection<PermissionName> permissionNames)
    {
        try
        {
            await _decisionAuditSink.RecordAsync(new PermissionDecisionAuditEvent
            {
                Kind = kind,
                PermissionNames = permissionNames is IReadOnlyList<PermissionName> list ? list : new List<PermissionName>(permissionNames),
                SubjectId = frame?.SubjectId,
                TenantId = frame?.TenantId,
                OccurredAt = _timeProvider.GetUtcNow(),
                Actor = frame?.SystemSubject is not null
                    ? "system"
                    : frame?.IsAuthenticated == true ? "user" : null,
                ActorServiceId = frame?.SystemSubject?.ServiceId
            }).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            _logger.LogError(
                exception,
                "Permission decision audit sink failed while recording {DecisionKind}",
                kind);
        }
    }
}
