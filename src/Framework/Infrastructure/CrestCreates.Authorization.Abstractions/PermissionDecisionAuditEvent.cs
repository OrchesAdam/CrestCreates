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
    SuperAdminBypass = 1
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
}

public interface IPermissionDecisionAuditSink
{
    Task RecordAsync(PermissionDecisionAuditEvent auditEvent, CancellationToken cancellationToken = default);
}
