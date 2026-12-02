using CrestCreates.Authorization.Abstractions;

namespace CrestCreates.Authorization;

/// <summary>
/// Default sink for hosts that have not wired authorization audit persistence. Hosts that run
/// Audit Logging replace it with an Accountability-backed sink.
/// </summary>
internal sealed class NullPermissionGrantAuditSink : IPermissionGrantAuditSink
{
    public Task RecordAsync(PermissionGrantAuditEvent auditEvent, CancellationToken cancellationToken = default)
        => Task.CompletedTask;
}
