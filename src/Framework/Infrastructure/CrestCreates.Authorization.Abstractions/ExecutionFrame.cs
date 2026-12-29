using System.Collections.Frozen;
using System.Collections.Immutable;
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
    private readonly FrozenSet<PermissionName> _permissions;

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
        IEnumerable<PermissionName>? permissions,
        SystemSubject? systemSubject = null)
    {
        if (systemSubject is not null)
        {
            if (!isAuthenticated)
            {
                throw new ArgumentException("A system subject frame must be authenticated.", nameof(isAuthenticated));
            }

            if (isSuperAdmin)
            {
                throw new ArgumentException("A system subject cannot be a super administrator.", nameof(isSuperAdmin));
            }

            if (subjectId != systemSubject.SubjectId)
            {
                throw new ArgumentException("A system subject frame must carry the system subject identity.", nameof(subjectId));
            }

            permissions = systemSubject.Permissions;
            authenticationProvider = SystemSubject.AuthenticationProviderName;
        }

        IsAuthenticated = isAuthenticated;
        IsSuperAdmin = isSuperAdmin;
        SubjectId = subjectId;
        TenantId = tenantId;
        SubjectTenantId = subjectTenantId;
        AuthenticationProvider = authenticationProvider;
        RoleNames = roleNames is null ? ImmutableArray<string>.Empty : ImmutableArray.CreateRange(roleNames);
        RoleIds = roleIds is null ? ImmutableArray<RoleId>.Empty : ImmutableArray.CreateRange(roleIds);
        ProviderRoleKeys = providerRoleKeys is null
            ? ImmutableArray<ProviderRoleKey>.Empty
            : ImmutableArray.CreateRange(providerRoleKeys);
        _permissions = permissions?.ToFrozenSet() ?? FrozenSet<PermissionName>.Empty;
        SystemSubject = systemSubject;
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

    /// <summary>Non-null only for explicit background/system execution frames.</summary>
    public SystemSubject? SystemSubject { get; }

    public bool IsSystemSubject => SystemSubject is not null;

    public bool IsGranted(PermissionName permissionName)
        => IsSuperAdmin || _permissions.Contains(permissionName);

    public static ExecutionFrame CreateSystem(SystemSubject systemSubject, TenantId? tenantId = null)
    {
        ArgumentNullException.ThrowIfNull(systemSubject);
        return new ExecutionFrame(
            isAuthenticated: true,
            isSuperAdmin: false,
            subjectId: systemSubject.SubjectId,
            tenantId: tenantId,
            subjectTenantId: tenantId,
            authenticationProvider: SystemSubject.AuthenticationProviderName,
            roleNames: null,
            roleIds: null,
            providerRoleKeys: null,
            permissions: systemSubject.Permissions,
            systemSubject: systemSubject);
    }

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
