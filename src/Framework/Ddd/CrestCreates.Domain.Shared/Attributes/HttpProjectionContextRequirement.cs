namespace CrestCreates.Domain.Shared.Attributes;

/// <summary>
/// Execution context an action requires. Framework-neutral declaration shape; the projection
/// maps it onto the capability descriptor's context contract, which the pipeline enforces
/// before authorization.
/// </summary>
public enum HttpProjectionContextRequirement
{
    /// <summary>Not declared; the projection default (host context) applies.</summary>
    Unspecified = 0,

    /// <summary>The action may run in the host context; no tenant is required.</summary>
    Host = 1,

    /// <summary>A resolved current tenant is required; blank tenant context fails closed.</summary>
    Tenant = 2,

    /// <summary>The action is explicitly reachable without an authenticated identity.</summary>
    Anonymous = 3
}