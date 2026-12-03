using System;
using CrestCreates.Core.Abstractions.Identity;
using CrestCreates.Domain.Shared.Permissions;

namespace CrestCreates.Authorization.Abstractions;

/// <summary>
/// A typed ACL row: one subject's Allow or Deny for a single permission on one resource
/// instance. Construction enforces the structural invariants (initialized identities, defined
/// effect, user-only deny) so no consumer ever re-validates them.
/// </summary>
public readonly record struct ResourceAclRecord
{
    public ResourceRef Resource { get; }

    public PermissionName PermissionName { get; }

    public SubjectRef Subject { get; }

    public ResourceAclEffect Effect { get; }

    public ResourceAclRecord(
        ResourceRef resource,
        PermissionName permissionName,
        SubjectRef subject,
        ResourceAclEffect effect)
    {
        if (resource.IsEmpty)
        {
            throw new ArgumentException("ACL entries require a non-empty resource reference.", nameof(resource));
        }

        if (permissionName.IsEmpty)
        {
            throw new ArgumentException("ACL entries require a permission name.", nameof(permissionName));
        }

        if (subject.IsEmpty)
        {
            throw new ArgumentException("ACL entries require an initialized subject.", nameof(subject));
        }

        if (effect is not (ResourceAclEffect.Allow or ResourceAclEffect.Deny))
        {
            throw new ArgumentOutOfRangeException(nameof(effect), effect, "Undefined ACL effect.");
        }

        if (effect == ResourceAclEffect.Deny && subject.Kind != PermissionGrantProviderType.User)
        {
            throw new ArgumentException(
                "ACL deny entries are only supported for user subjects.", nameof(subject));
        }

        Resource = resource;
        PermissionName = permissionName;
        Subject = subject;
        Effect = effect;
    }
}
