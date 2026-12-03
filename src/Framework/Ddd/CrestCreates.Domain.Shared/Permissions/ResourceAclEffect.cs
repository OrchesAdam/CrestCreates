namespace CrestCreates.Domain.Shared.Permissions;

/// <summary>
/// The effect an ACL row has on one resource/permission/subject triple. Zero is deliberately
/// undefined so an unset column can never read as an allow.
/// </summary>
public enum ResourceAclEffect
{
    Allow = 1,
    Deny = 2
}
