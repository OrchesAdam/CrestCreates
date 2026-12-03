using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Core.Abstractions.Identity;
using CrestCreates.Domain.Shared.Permissions;

namespace CrestCreates.Authorization.Abstractions;

/// <summary>
/// An attribute-based authorization policy (ABAC) for <see cref="ResourceDataScopeMode.Policy"/>.
/// Policies are registered per (resource type, permission name) through the composition-time
/// definition providers and frozen at startup; they are code — no rule DSL, no external PDP and no
/// runtime registration. Implementations receive the typed execution facts plus the resource
/// snapshot from the declared <see cref="IResourceAttributeProvider"/>. Throwing or cancelling is
/// fail-closed (<c>PolicyError</c>), never an allow.
/// </summary>
public interface IResourceAuthorizationPolicy
{
    Task<ResourcePolicyVerdict> EvaluateAsync(
        ResourcePolicyContext context,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// The closed policy verdict table. Numeric values are stable; adding a verdict is a contract
/// change shipped with evaluator coverage, never a runtime registration.
/// </summary>
public enum ResourcePolicyVerdict
{
    Deny = 0,

    Allow = 1
}

/// <summary>
/// The typed facts handed to a policy: the frame subject, the resolved tenant, the permission,
/// the resource reference and the subject's role facts. The resource snapshot is the object
/// returned by the resource type's declared <see cref="IResourceAttributeProvider"/>; it is typed
/// by the (provider, policy) declaration pair and may be <c>null</c> when the provider returns
/// nothing — each policy decides what a missing snapshot means.
/// </summary>
public sealed class ResourcePolicyContext
{
    public ResourcePolicyContext(
        SubjectId? subjectId,
        TenantId? tenantId,
        PermissionName permission,
        ResourceRef resource,
        IReadOnlyList<RoleId> roleIds,
        IReadOnlyList<ProviderRoleKey> providerRoleKeys,
        object? resourceSnapshot)
    {
        if (permission.IsEmpty)
        {
            throw new ArgumentException("Permission name cannot be empty.", nameof(permission));
        }

        if (resource.IsEmpty)
        {
            throw new ArgumentException("Resource reference cannot be empty.", nameof(resource));
        }

        ArgumentNullException.ThrowIfNull(roleIds);
        ArgumentNullException.ThrowIfNull(providerRoleKeys);

        SubjectId = subjectId;
        TenantId = tenantId;
        Permission = permission;
        Resource = resource;
        RoleIds = roleIds;
        ProviderRoleKeys = providerRoleKeys;
        ResourceSnapshot = resourceSnapshot;
    }

    public SubjectId? SubjectId { get; }

    public TenantId? TenantId { get; }

    public PermissionName Permission { get; }

    public ResourceRef Resource { get; }

    public IReadOnlyList<RoleId> RoleIds { get; }

    public IReadOnlyList<ProviderRoleKey> ProviderRoleKeys { get; }

    /// <summary>The snapshot object declared by the resource type's attribute provider.</summary>
    public object? ResourceSnapshot { get; }
}

/// <summary>
/// Supplies the resource snapshot that <see cref="ResourceDataScopeMode.Policy"/> hands to its
/// policies. Declared once per resource type through the definition builder and resolved from DI;
/// returning <c>null</c> means "no snapshot available" and the policies decide. Provider failures
/// surface as fail-closed <c>PolicyError</c> denials, never as allows.
/// </summary>
public interface IResourceAttributeProvider
{
    Task<object?> FindSnapshotAsync(ResourceRef resource, CancellationToken cancellationToken = default);
}
