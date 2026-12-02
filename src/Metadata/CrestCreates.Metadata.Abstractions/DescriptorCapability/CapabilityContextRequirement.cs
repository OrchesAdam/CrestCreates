namespace CrestCreates.Metadata.Abstractions.DescriptorCapability;

/// <summary>
/// The execution context a capability requires. The capability pipeline enforces it before
/// authorization: a <see cref="Tenant"/> capability with a blank current tenant is rejected
/// deterministically and never runs against the host context.
/// </summary>
public enum CapabilityContextRequirement
{
    /// <summary>No tenant context is required; the capability may run in the host context.</summary>
    Host = 0,

    /// <summary>A resolved current tenant is required; blank tenant context fails closed.</summary>
    Tenant = 1,

    /// <summary>The capability is explicitly reachable without an authenticated identity.</summary>
    Anonymous = 2
}