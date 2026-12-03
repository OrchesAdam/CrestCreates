using System.Collections.Generic;
using System.Linq;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.Core.Abstractions.Identity;

namespace CrestCreates.Authorization;

public class PermissionDefinitionManager : IPermissionDefinitionManager
{
    private readonly PermissionCatalog _catalog;

    public PermissionDefinitionManager(IEnumerable<IPermissionDefinitionProvider> providers)
    {
        _catalog = PermissionCatalog.Build(providers);
    }

    public PermissionDefinition Get(string name) => _catalog.Get(name);

    public PermissionDefinition? GetOrNull(string name) => _catalog.GetOrNull(name);

    public bool Contains(PermissionName name) => _catalog.Contains(name);

    public IEnumerable<PermissionDefinition> GetPermissions() => _catalog.Permissions;

    public IEnumerable<PermissionGroupDefinition> GetGroups() => _catalog.Groups;
}

internal class PermissionDefinitionContext : IPermissionDefinitionContext
{
    private readonly Dictionary<string, PermissionGroupDefinition> _groups;

    public PermissionDefinitionContext()
    {
        _groups = new Dictionary<string, PermissionGroupDefinition>();
    }

    public PermissionGroupDefinition AddGroup(string name, string? displayName = null)
    {
        if (_groups.ContainsKey(name))
        {
            throw new System.InvalidOperationException($"Permission group '{name}' already exists.");
        }

        var group = new PermissionGroupDefinition(name, displayName);
        _groups[name] = group;
        return group;
    }

    public PermissionGroupDefinition? GetGroupOrNull(string name)
    {
        return _groups.TryGetValue(name, out var group) ? group : null;
    }

    public void RemoveGroup(string name)
    {
        _groups.Remove(name);
    }

    public IEnumerable<PermissionGroupDefinition> GetGroups()
    {
        return _groups.Values;
    }

    public IEnumerable<PermissionDefinition> GetPermissions()
    {
        foreach (var group in _groups.Values)
        {
            foreach (var permission in group.GetAllPermissions())
            {
                yield return permission;
            }
        }
    }

    public PermissionDefinition? GetPermissionOrNull(string name)
    {
        return GetPermissions().FirstOrDefault(p => p.Name == name);
    }
}
