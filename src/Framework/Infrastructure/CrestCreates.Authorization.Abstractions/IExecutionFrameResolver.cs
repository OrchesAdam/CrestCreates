namespace CrestCreates.Authorization.Abstractions;

/// <summary>
/// Single admission decision point: turns the authenticated principal, the resolved ambient tenant
/// and directory identity records into an immutable execution frame. Claim parsing happens only here.
/// </summary>
public interface IExecutionFrameResolver
{
    Task<ExecutionFrameResolution> ResolveAsync(
        ExecutionFrameResolutionContext context,
        CancellationToken cancellationToken = default);
}
