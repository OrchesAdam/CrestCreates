using System;
using System.Collections.Generic;
using System.Linq;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.Core.Abstractions.Identity;
using CrestCreates.Metadata.DescriptorCapability;

namespace CrestCreates.DynamicApi;

/// <summary>
/// Declaration-side closure: every permission name a capability descriptor declares must exist in
/// the frozen permission catalog. A misspelled declaration fails host startup instead of being
/// silently denied at request time. Runs only when the host wires the authorization surface
/// (an <see cref="IPermissionDefinitionManager"/> is registered); capability fixtures without an
/// authorization store keep their existing behavior.
/// </summary>
internal static class CapabilityPermissionClosureValidator
{
    public static void Validate(ICapabilityRegistry capabilityRegistry, IPermissionDefinitionManager definitions)
    {
        ArgumentNullException.ThrowIfNull(capabilityRegistry);
        ArgumentNullException.ThrowIfNull(definitions);

        var missing = new List<string>();
        foreach (var descriptor in capabilityRegistry.GetAll())
        {
            foreach (var permissionName in descriptor.Permissions.Distinct(StringComparer.Ordinal))
            {
                if (!IsDefined(definitions, permissionName))
                {
                    missing.Add($"capability '{descriptor.Name}' v{descriptor.Version} -> '{permissionName}'");
                }
            }
        }

        if (missing.Count > 0)
        {
            throw new InvalidOperationException(
                "Capability permission declaration closure failed: the following declared permission names are not " +
                "defined in the permission catalog: " + string.Join("; ", missing));
        }
    }

    private static bool IsDefined(IPermissionDefinitionManager definitions, string permissionName)
    {
        if (string.IsNullOrWhiteSpace(permissionName))
        {
            return false;
        }

        return definitions.Contains(new PermissionName(permissionName));
    }
}
