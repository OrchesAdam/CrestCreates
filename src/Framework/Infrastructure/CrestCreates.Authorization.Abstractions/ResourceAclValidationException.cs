using System;
using CrestCreates.Core.Abstractions.Identity;

namespace CrestCreates.Authorization.Abstractions;

/// <summary>
/// Deterministic write-path rejection for an ACL entry. Raised before any storage operation,
/// so a rejected write leaves no side effect.
/// </summary>
public sealed class ResourceAclValidationException : InvalidOperationException
{
    public const string PermissionNotDefinedCode = "ACL_PERMISSION_NOT_DEFINED";
    public const string TenantContextRequiredCode = "ACL_TENANT_CONTEXT_REQUIRED";

    private ResourceAclValidationException(string code, string message)
        : base(message)
    {
        Code = code;
    }

    public string Code { get; }

    public static ResourceAclValidationException NotDefined(PermissionName permissionName)
        => new(
            PermissionNotDefinedCode,
            $"Permission '{permissionName.Value}' is not defined in the permission catalog; the ACL entry was rejected.");

    public static ResourceAclValidationException TenantContextRequired(string reason)
        => new(TenantContextRequiredCode, reason);
}
