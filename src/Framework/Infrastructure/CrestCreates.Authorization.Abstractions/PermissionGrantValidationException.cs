using System;
using CrestCreates.Core.Abstractions.Identity;

namespace CrestCreates.Authorization.Abstractions;

/// <summary>
/// Deterministic write-path rejection for a permission grant. Raised before any storage
/// operation, so a rejected write leaves no side effect.
/// </summary>
public sealed class PermissionGrantValidationException : InvalidOperationException
{
    public const string PermissionNotDefinedCode = "PERMISSION_NOT_DEFINED";
    public const string ScopeNotAssignableCode = "PERMISSION_SCOPE_NOT_ASSIGNABLE";
    public const string InvalidExpiryCode = "PERMISSION_EXPIRY_INVALID";

    private PermissionGrantValidationException(string code, PermissionName permissionName, string message)
        : base(message)
    {
        Code = code;
        PermissionName = permissionName;
    }

    public string Code { get; }

    public PermissionName PermissionName { get; }

    public static PermissionGrantValidationException NotDefined(PermissionName permissionName)
        => new(
            PermissionNotDefinedCode,
            permissionName,
            $"Permission '{permissionName.Value}' is not defined in the permission catalog; the grant was rejected.");

    public static PermissionGrantValidationException ScopeNotAssignable(
        PermissionName permissionName,
        string definitionScopes,
        string grantScope)
        => new(
            ScopeNotAssignableCode,
            permissionName,
            $"Permission '{permissionName.Value}' is assignable only in scope(s) '{definitionScopes}', " +
            $"but the grant targets scope '{grantScope}'.");

    public static PermissionGrantValidationException InvalidExpiry(PermissionName permissionName)
        => new(
            InvalidExpiryCode,
            permissionName,
            $"Permission '{permissionName.Value}' grant expiry must be a future UTC timestamp.");
}
