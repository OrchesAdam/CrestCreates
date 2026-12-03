namespace CrestCreates.MultiTenancy.Abstract;

/// <summary>
/// Marker metadata for endpoints that should skip tenant resolution.
/// </summary>
public sealed class SkipTenantResolutionMetadata
{
    public SkipTenantResolutionMetadata() { }

    public SkipTenantResolutionMetadata(bool allowTenantPrincipalWithoutContext)
    {
        AllowTenantPrincipalWithoutContext = allowTenantPrincipalWithoutContext;
    }

    /// <summary>Allows a tenant principal without a resolved tenant on a tenant-independent endpoint.</summary>
    public bool AllowTenantPrincipalWithoutContext { get; }
}
