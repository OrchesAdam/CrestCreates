using System;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Core.Abstractions.Identity;
using CrestCreates.Domain.Shared.Permissions;

namespace CrestCreates.Authorization.Abstractions;

public enum ResourceAclAuditEventType
{
    Upserted = 0,
    Removed = 1,
    Cleared = 2
}

/// <summary>
/// Typed ACL-change event emitted after a row is written or removed. The event carries typed
/// identities only; persistence into Audit Logging is a host-provided sink concern.
/// </summary>
public sealed class ResourceAclAuditEvent
{
    public ResourceAclAuditEventType EventType { get; init; }
    public TenantId TenantId { get; init; }
    public ResourceRef Resource { get; init; }
    public PermissionName? PermissionName { get; init; }
    public SubjectRef? Subject { get; init; }
    public ResourceAclEffect? Effect { get; init; }
    public int? AffectedCount { get; init; }
    public SubjectId? ActorSubjectId { get; init; }
    public DateTimeOffset OccurredAt { get; init; }
}

public interface IResourceAclAuditSink
{
    Task RecordAsync(ResourceAclAuditEvent auditEvent, CancellationToken cancellationToken = default);
}
