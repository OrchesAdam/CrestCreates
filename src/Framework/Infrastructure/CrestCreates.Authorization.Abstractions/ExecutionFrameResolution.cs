namespace CrestCreates.Authorization.Abstractions;

/// <summary>
/// Request-level facts the endpoint declared before admission, e.g. tenant-agnostic endpoints
/// that explicitly opt out of tenant resolution.
/// </summary>
public readonly record struct ExecutionFrameResolutionContext(
    bool IsTenantAgnosticEndpoint,
    bool AllowTenantPrincipalWithoutContext)
{
    public static ExecutionFrameResolutionContext Default => new(
        IsTenantAgnosticEndpoint: false,
        AllowTenantPrincipalWithoutContext: false);
}

public enum ExecutionFrameRejection
{
    None = 0,

    /// <summary>Authenticated principal has no active directory identity record; the identity must not be admitted.</summary>
    IdentityNotActive = 1,

    /// <summary>The directory identity record's tenant does not permit entering the resolved tenant context.</summary>
    TenantBoundaryViolation = 2
}

public sealed class ExecutionFrameResolution
{
    private ExecutionFrameResolution(ExecutionFrame? frame, ExecutionFrameRejection rejection)
    {
        Frame = frame;
        Rejection = rejection;
    }

    public ExecutionFrame? Frame { get; }

    public ExecutionFrameRejection Rejection { get; }

    public bool Succeeded => Frame is not null;

    public static ExecutionFrameResolution Success(ExecutionFrame frame) => new(frame, ExecutionFrameRejection.None);

    public static ExecutionFrameResolution Rejected(ExecutionFrameRejection rejection) => new(null, rejection);
}
