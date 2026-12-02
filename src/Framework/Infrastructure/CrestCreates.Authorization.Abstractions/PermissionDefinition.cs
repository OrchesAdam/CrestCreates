using System.Collections.Generic;

namespace CrestCreates.Authorization.Abstractions;

public class PermissionDefinition
{
    public string Name { get; }
    public string DisplayName { get; internal set; }
    public string? Description { get; internal set; }
    public PermissionDefinition? Parent { get; internal set; }
    public List<PermissionDefinition> Children { get; }
    public string? GroupName { get; internal set; }
    public PermissionAssignableScopes AssignableScopes { get; }

    public PermissionDefinition(
        string name,
        string? displayName = null,
        string? description = null,
        PermissionAssignableScopes assignableScopes = PermissionAssignableScopes.Both)
    {
        Name = name ?? throw new System.ArgumentNullException(nameof(name));
        DisplayName = displayName ?? name;
        Description = description;
        AssignableScopes = assignableScopes;
        Children = new List<PermissionDefinition>();
    }

    public PermissionDefinition AddChild(
        string name,
        string? displayName = null,
        string? description = null,
        PermissionAssignableScopes assignableScopes = PermissionAssignableScopes.Both)
    {
        var child = new PermissionDefinition(name, displayName, description, assignableScopes)
        {
            Parent = this,
            GroupName = this.GroupName
        };

        Children.Add(child);
        return child;
    }

    public IEnumerable<PermissionDefinition> GetAllDescendants()
    {
        foreach (var child in Children)
        {
            yield return child;

            foreach (var descendant in child.GetAllDescendants())
            {
                yield return descendant;
            }
        }
    }
}
