namespace CrestCreates.Authorization.Abstractions;

/// <summary>
/// Establishes an explicit <see cref="SystemSubject"/> execution frame for a background job or
/// message consumer. The returned scope restores the previous frame. The optional tenant binds
/// the frame to the tenant being processed; ambient tenant switching remains the caller's job.
/// </summary>
public interface ISystemSubjectExecutionScope
{
    IDisposable Begin(SystemSubject subject, string? tenantId = null);
}
