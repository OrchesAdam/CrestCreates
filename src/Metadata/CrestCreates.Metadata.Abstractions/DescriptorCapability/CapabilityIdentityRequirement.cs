namespace CrestCreates.Metadata.Abstractions.DescriptorCapability;

/// <summary>
/// The identity a capability requires independently of its permission list. Enforced by the
/// capability pipeline before authorization so permission-less self-service actions still
/// reject anonymous callers deterministically.
/// </summary>
public enum CapabilityIdentityRequirement
{
    /// <summary>No identity requirement beyond what the declared permissions imply.</summary>
    None = 0,

    /// <summary>An authenticated identity is required even when no permission is declared.</summary>
    Authenticated = 1
}