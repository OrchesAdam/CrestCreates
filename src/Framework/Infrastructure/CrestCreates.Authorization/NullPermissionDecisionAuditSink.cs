using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Authorization.Abstractions;

namespace CrestCreates.Authorization;

internal sealed class NullPermissionDecisionAuditSink : IPermissionDecisionAuditSink
{
    public Task RecordAsync(PermissionDecisionAuditEvent auditEvent, CancellationToken cancellationToken = default)
        => Task.CompletedTask;
}
