using System;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Core.Abstractions.Identity;
using CrestCreates.Domain.Shared.Permissions;

namespace CrestCreates.Authorization.Abstractions;

public enum PermissionGrantAuditEventType
{
    Granted = 0,
    Revoked = 1
}

/// <summary>
/// Typed authorization-change event emitted after a grant row is written or removed. The event
/// carries typed identities only; persistence into Audit Logging is a host-provided sink concern.
/// </summary>
public sealed class PermissionGrantAuditEvent
{
    public PermissionGrantAuditEventType EventType { get; init; }
    public PermissionName PermissionName { get; init; }
    public SubjectRef Subject { get; init; }
    public PermissionGrantScope Scope { get; init; }
    public TenantId? TenantId { get; init; }
    public SubjectId? ActorSubjectId { get; init; }
    public bool IsSuperAdminOverride { get; init; }
    public DateTimeOffset OccurredAt { get; init; }
}

public interface IPermissionGrantAuditSink
{
    Task RecordAsync(PermissionGrantAuditEvent auditEvent, CancellationToken cancellationToken = default);
}
