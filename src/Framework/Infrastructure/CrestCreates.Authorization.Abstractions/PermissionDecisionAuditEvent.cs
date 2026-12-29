using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Core.Abstractions.Identity;
using CrestCreates.Domain.Shared.Permissions;

namespace CrestCreates.Authorization.Abstractions;

public enum PermissionDecisionKind
{
    Denied = 0,
    SuperAdminBypass = 1,
    SystemSubjectGranted = 2
}

/// <summary>
/// Typed permission-decision event for denials and super-admin bypasses. The event carries typed
/// identities only; persistence into Audit Logging is a host-provided sink concern. Decision audit
/// is observability: a sink failure must never flip a grant into a denial or an error.
/// </summary>
public sealed class PermissionDecisionAuditEvent
{
    public PermissionDecisionKind Kind { get; init; }
    public IReadOnlyList<PermissionName> PermissionNames { get; init; } = Array.Empty<PermissionName>();
    public SubjectId? SubjectId { get; init; }
    public TenantId? TenantId { get; init; }
    public DateTimeOffset OccurredAt { get; init; }

    /// <summary><c>system</c> for a SystemSubject frame, <c>user</c> for an authenticated request principal.</summary>
    public string? Actor { get; init; }

    /// <summary>Job/consumer identity carried by a SystemSubject frame, for example <c>erp.job.low-stock-scan</c>.</summary>
    public string? ActorServiceId { get; init; }

    /// <summary>Set when the decision was instance-level; batch decisions leave the resource pair unset.</summary>
    public ResourceTypeRef? ResourceType { get; init; }

    public ResourceId? ResourceId { get; init; }

    /// <summary>The closed resource-decision code when the event came from the resource kernel.</summary>
    public ResourceAuthorizationDecisionCode? ResourceDecisionCode { get; init; }
}

public interface IPermissionDecisionAuditSink
{
    Task RecordAsync(PermissionDecisionAuditEvent auditEvent, CancellationToken cancellationToken = default);
}
