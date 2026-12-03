namespace CrestCreates.Authorization.Abstractions;

/// <summary>
/// The declared instance-level data scope of a resource type. The mode is frozen at startup with
/// its <see cref="ResourceAuthorizationDefinition"/>; evaluation follows the kernel priority
/// (super-admin bypass, explicit denies, mode-specific allow, default deny). Declaring a mode the
/// kernel cannot satisfy never allows by default: <see cref="Acl"/> and <see cref="Policy"/>
/// without a matching store row or registered policy deny.
/// </summary>
public enum ResourceDataScopeMode
{
    /// <summary>The action permission covers every instance in the tenant (current semantics).</summary>
    Tenant = 0,

    /// <summary>The instance owner supplied by the registered owner provider must equal the frame subject.</summary>
    Owner = 1,

    /// <summary>An instance ACL row decides; no matching allow row denies.</summary>
    Acl = 2,

    /// <summary>A registered policy must decide; a missing policy denies.</summary>
    Policy = 3
}
