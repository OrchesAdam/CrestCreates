using System.Collections.Generic;
using CrestCreates.Core.Abstractions.Identity;

namespace CrestCreates.Authorization.Abstractions;

/// <summary>
/// The frozen permission catalog contract: built once at startup from the explicit
/// <see cref="IPermissionDefinitionProvider"/> declarations plus generated contributions,
/// read-only afterwards. The catalog is a contract, not a truth — it answers whether a name
/// exists, how it is displayed and which grant scopes are assignable; it never participates in
/// authorization decisions.
/// </summary>
public interface IPermissionDefinitionManager
{
    PermissionDefinition Get(string name);
    PermissionDefinition? GetOrNull(string name);
    bool Contains(PermissionName name);
    IEnumerable<PermissionDefinition> GetPermissions();
    IEnumerable<PermissionGroupDefinition> GetGroups();
}
