namespace CrestCreates.Authorization.Abstractions;

/// <summary>
/// The grant scopes a permission may be written in. The permission catalog is the single truth:
/// write-path validation rejects a grant whose target scope is not assignable for the permission.
/// </summary>
public enum PermissionAssignableScopes
{
    /// <summary>Global (host) and tenant-scoped grants are both assignable.</summary>
    Both = 0,

    /// <summary>Only Global-scope (host) grants are assignable; tenant admins cannot grant it in tenant scope.</summary>
    HostOnly = 1,

    /// <summary>Only tenant-scoped grants are assignable.</summary>
    Tenant = 2
}
