using CrestCreates.Core.Abstractions.Identity;
using CrestCreates.Domain.Shared.Permissions;

namespace CrestCreates.Authorization.Abstractions;

/// <summary>
/// Immutable admission facts resolved once at the request boundary. Downstream consumers
/// (permission checker, capability pipeline, handlers) read this frame instead of parsing
/// claims or re-deciding tenant and permission admission.
/// </summary>
public sealed class ExecutionFrame
{
    private readonly HashSet<PermissionName> _permissions;

    public ExecutionFrame(
        bool isAuthenticated,
        bool isSuperAdmin,
        SubjectId? subjectId,
        TenantId? tenantId,
        TenantId? subjectTenantId,
        string? authenticationProvider,
        IReadOnlyList<string>? roleNames,
        IReadOnlyList<RoleId>? roleIds,
        IReadOnlyList<ProviderRoleKey>? providerRoleKeys,
        IEnumerable<PermissionName>? permissions)
    {
        IsAuthenticated = isAuthenticated;
        IsSuperAdmin = isSuperAdmin;
        SubjectId = subjectId;
        TenantId = tenantId;
        SubjectTenantId = subjectTenantId;
        AuthenticationProvider = authenticationProvider;
        RoleNames = roleNames ?? Array.Empty<string>();
        RoleIds = roleIds ?? Array.Empty<RoleId>();
        ProviderRoleKeys = providerRoleKeys ?? Array.Empty<ProviderRoleKey>();
        _permissions = permissions is null
            ? new HashSet<PermissionName>()
            : new HashSet<PermissionName>(permissions);
    }

    public static ExecutionFrame Anonymous { get; } = CreateAnonymous(tenantId: null);

    public bool IsAuthenticated { get; }

    /// <summary>Directory identity fact; never derived from a token claim.</summary>
    public bool IsSuperAdmin { get; }

    public SubjectId? SubjectId { get; }

    /// <summary>Resolved ambient tenant context; <c>null</c> means the host context.</summary>
    public TenantId? TenantId { get; }

    /// <summary>Tenant binding of the directory identity record; informational for provider subjects without a record.</summary>
    public TenantId? SubjectTenantId { get; }

    public string? AuthenticationProvider { get; }

    public IReadOnlyList<string> RoleNames { get; }

    public IReadOnlyList<RoleId> RoleIds { get; }

    public IReadOnlyList<ProviderRoleKey> ProviderRoleKeys { get; }

    public IReadOnlySet<PermissionName> Permissions => _permissions;

    public bool IsGranted(PermissionName permissionName)
        => IsSuperAdmin || _permissions.Contains(permissionName);

    public static ExecutionFrame CreateAnonymous(TenantId? tenantId) => new(
        isAuthenticated: false,
        isSuperAdmin: false,
        subjectId: null,
        tenantId: tenantId,
        subjectTenantId: null,
        authenticationProvider: null,
        roleNames: null,
        roleIds: null,
        providerRoleKeys: null,
        permissions: null);
}
