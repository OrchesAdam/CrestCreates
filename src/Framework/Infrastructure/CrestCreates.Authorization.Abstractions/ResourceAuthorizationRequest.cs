using System;
using System.Collections.Generic;
using CrestCreates.Core.Abstractions.Identity;
using CrestCreates.Domain.Shared.Permissions;

namespace CrestCreates.Authorization.Abstractions;

/// <summary>
/// A single instance-level decision request. The subject and ambient tenant come from the
/// execution frame; the request states the action permission, the resource reference and the
/// resource's owning tenant, which the kernel cross-checks against the frame.
/// </summary>
public sealed class ResourceAuthorizationRequest
{
    public ResourceAuthorizationRequest(
        PermissionName permission,
        TenantId? tenantId,
        ResourceRef resource)
    {
        if (permission.IsEmpty)
        {
            throw new ArgumentException("Permission name cannot be empty.", nameof(permission));
        }

        if (resource.IsEmpty)
        {
            throw new ArgumentException("Resource reference cannot be empty.", nameof(resource));
        }

        Permission = permission;
        TenantId = tenantId;
        Resource = resource;
    }

    public PermissionName Permission { get; }

    /// <summary>The owning tenant of the resource; <c>null</c> means host-level. Must equal the frame tenant.</summary>
    public TenantId? TenantId { get; }

    public ResourceRef Resource { get; }
}

/// <summary>
/// A list-page decision request: one permission and tenant for many resources of any registered
/// types. The kernel must answer in one pass (no per-resource store round trips).
/// </summary>
public sealed class ResourceAuthorizationBatchRequest
{
    public ResourceAuthorizationBatchRequest(
        PermissionName permission,
        TenantId? tenantId,
        IReadOnlyList<ResourceRef> resources)
    {
        if (permission.IsEmpty)
        {
            throw new ArgumentException("Permission name cannot be empty.", nameof(permission));
        }

        ArgumentNullException.ThrowIfNull(resources);

        foreach (var resource in resources)
        {
            if (resource.IsEmpty)
            {
                throw new ArgumentException("Resource reference cannot be empty.", nameof(resources));
            }
        }

        Permission = permission;
        TenantId = tenantId;
        Resources = resources;
    }

    public PermissionName Permission { get; }

    public TenantId? TenantId { get; }

    public IReadOnlyList<ResourceRef> Resources { get; }
}

/// <summary>
/// A resource decision: allowed or denied plus the closed decision code. Results never carry
/// exception state — infrastructure failures fail closed at the call boundary, they do not become
/// allow results.
/// </summary>
public sealed class ResourceAuthorizationResult
{
    private ResourceAuthorizationResult(bool isAllowed, ResourceAuthorizationDecisionCode code)
    {
        IsAllowed = isAllowed;
        Code = code;
    }

    public static ResourceAuthorizationResult Allowed { get; } =
        new(isAllowed: true, ResourceAuthorizationDecisionCode.Allowed);

    public static ResourceAuthorizationResult SuperAdminBypass { get; } =
        new(isAllowed: true, ResourceAuthorizationDecisionCode.SuperAdminBypass);

    public bool IsAllowed { get; }

    public ResourceAuthorizationDecisionCode Code { get; }

    public static ResourceAuthorizationResult Deny(ResourceAuthorizationDecisionCode code)
        => code is ResourceAuthorizationDecisionCode.Allowed or ResourceAuthorizationDecisionCode.SuperAdminBypass
            ? throw new ArgumentOutOfRangeException(
                nameof(code), code, "A denial must use a denial code.")
            : new ResourceAuthorizationResult(isAllowed: false, code);
}
