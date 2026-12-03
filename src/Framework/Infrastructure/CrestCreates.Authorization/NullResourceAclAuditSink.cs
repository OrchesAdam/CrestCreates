using CrestCreates.Authorization.Abstractions;

namespace CrestCreates.Authorization;

internal sealed class NullResourceAclAuditSink : IResourceAclAuditSink
{
    public Task RecordAsync(ResourceAclAuditEvent auditEvent, CancellationToken cancellationToken = default)
        => Task.CompletedTask;
}
