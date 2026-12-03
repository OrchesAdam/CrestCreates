using System;
using CrestCreates.Core.Abstractions.Identity;
using CrestCreates.Domain.Entities;
using CrestCreates.Domain.Shared.Permissions;

namespace CrestCreates.Domain.Permission;

public class PermissionGrant : Entity<Guid>
{
    public string PermissionName { get; set; } = string.Empty;
    public PermissionGrantProviderType ProviderType { get; set; }
    public string ProviderKey { get; set; } = string.Empty;
    public PermissionGrantScope Scope { get; set; } = PermissionGrantScope.Global;
    public string? TenantId { get; set; }

    /// <summary>
    /// Optional UTC expiry. A grant past its expiry is not evaluated; the store filters it out.
    /// </summary>
    public DateTime? ExpiresAt { get; set; }

    public PermissionGrant()
    {
    }

    public PermissionGrant(
        Guid id,
        PermissionName permissionName,
        SubjectRef subject,
        PermissionGrantScope scope = PermissionGrantScope.Global,
        TenantId? tenantId = null,
        DateTime? expiresAt = null)
    {
        Id = id;
        PermissionName = permissionName.RequireValue();
        ProviderType = subject.Kind;
        ProviderKey = subject.CanonicalKey;
        Scope = scope is PermissionGrantScope.Global or PermissionGrantScope.Tenant
            ? scope
            : throw new ArgumentOutOfRangeException(nameof(scope), scope, "Undefined permission grant scope.");
        if (Scope == PermissionGrantScope.Tenant)
        {
            if (tenantId is null || tenantId.Value.IsEmpty)
            {
                throw new ArgumentException(
                    "Tenant-scoped grants require a non-empty tenant id.", nameof(tenantId));
            }

            TenantId = tenantId.Value.RequireValue();
        }
        else
        {
            TenantId = null;
        }

        if (expiresAt is { } expiry)
        {
            if (expiry.Kind != DateTimeKind.Utc)
            {
                throw new ArgumentException("Permission grant expiry must be a UTC timestamp.", nameof(expiresAt));
            }

            ExpiresAt = expiry;
        }
    }
}
