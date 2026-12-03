using System;
using CrestCreates.Core.Abstractions.Identity;
using CrestCreates.Domain.Entities;
using CrestCreates.Domain.Shared.Permissions;

namespace CrestCreates.Domain.Permission;

/// <summary>
/// One access-control row for a resource instance: a subject holds Allow or Deny for a single
/// permission. Rows are always tenant-scoped; the resource identity columns are the canonical
/// spellings produced by the owning resource type.
/// </summary>
public class ResourceAclEntry : Entity<Guid>
{
    public string TenantId { get; set; } = string.Empty;
    public string ResourceType { get; set; } = string.Empty;
    public string ResourceId { get; set; } = string.Empty;
    public string PermissionName { get; set; } = string.Empty;
    public PermissionGrantProviderType SubjectKind { get; set; }
    public string SubjectKey { get; set; } = string.Empty;
    public ResourceAclEffect Effect { get; set; } = ResourceAclEffect.Allow;

    public ResourceAclEntry()
    {
    }

    public ResourceAclEntry(
        Guid id,
        TenantId tenantId,
        ResourceRef resource,
        PermissionName permissionName,
        SubjectRef subject,
        ResourceAclEffect effect)
    {
        if (tenantId.IsEmpty)
        {
            throw new ArgumentException("ACL entries require a non-empty tenant id.", nameof(tenantId));
        }

        if (resource.IsEmpty)
        {
            throw new ArgumentException("ACL entries require a non-empty resource reference.", nameof(resource));
        }

        if (subject.IsEmpty)
        {
            throw new ArgumentException("ACL entries require an initialized subject.", nameof(subject));
        }

        if (effect is not (ResourceAclEffect.Allow or ResourceAclEffect.Deny))
        {
            throw new ArgumentOutOfRangeException(nameof(effect), effect, "Undefined ACL effect.");
        }

        // A deny held by a role or provider role would let a membership change revoke access
        // decisions nobody audited; deny stays user-only until a dedicated policy model exists.
        if (effect == ResourceAclEffect.Deny && subject.Kind != PermissionGrantProviderType.User)
        {
            throw new ArgumentException(
                "ACL deny entries are only supported for user subjects.", nameof(subject));
        }

        Id = id;
        TenantId = tenantId.RequireValue();
        ResourceType = resource.Type.RequireValue();
        ResourceId = resource.Id.RequireValue();
        PermissionName = permissionName.RequireValue();
        SubjectKind = subject.Kind;
        SubjectKey = subject.CanonicalKey;
        Effect = effect;
    }
}
