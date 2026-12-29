using CrestCreates.Authorization.Abstractions;
using CrestCreates.Domain.Shared.Permissions;

namespace CrestCreates.Authorization;

public sealed class SystemSubjectExecutionScope(
    IExecutionFrameAccessor frameAccessor) : ISystemSubjectExecutionScope
{
    public IDisposable Begin(SystemSubject subject, string? tenantId = null)
    {
        ArgumentNullException.ThrowIfNull(subject);
        return frameAccessor.Change(ExecutionFrame.CreateSystem(subject, TenantId.From(tenantId)));
    }
}
