using CrestCreates.Core.Abstractions.Identity;

namespace CrestCreates.Application.Features;

public static class FeatureManagementPermissions
{
    internal const string ReadValue = "FeatureManagement.Read";
    public static PermissionName Read { get; } = new(ReadValue);

    internal const string ManageGlobalValue = "FeatureManagement.ManageGlobal";
    public static PermissionName ManageGlobal { get; } = new(ManageGlobalValue);

    internal const string ManageTenantValue = "FeatureManagement.ManageTenant";
    public static PermissionName ManageTenant { get; } = new(ManageTenantValue);
}
