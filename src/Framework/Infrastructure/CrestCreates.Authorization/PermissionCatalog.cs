using System;
using System.Collections.Generic;
using System.Linq;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.Core.Abstractions.Identity;

namespace CrestCreates.Authorization;

/// <summary>
/// Frozen build of the permission catalog. Aggregates every
/// <see cref="IPermissionDefinitionProvider"/> once (explicit declarations plus generated
/// contributions registered in DI), validates name syntax and duplicate definitions, and then
/// exposes read-only indexes. Any violation fails the build — the catalog never self-heals at
/// runtime and never silently drops a definition.
/// </summary>
public sealed class PermissionCatalog
{
    private const int MaxSegmentLength = 64;
    private const int MaxNameLength = 256;

    private readonly Dictionary<string, PermissionDefinition> _permissions;
    private readonly IReadOnlyList<PermissionGroupDefinition> _groups;
    private readonly IReadOnlyList<PermissionDefinition> _allPermissions;

    private PermissionCatalog(
        IReadOnlyList<PermissionGroupDefinition> groups,
        IReadOnlyList<PermissionDefinition> permissions)
    {
        _groups = groups;
        _allPermissions = permissions;
        _permissions = _allPermissions.ToDictionary(
            permission => permission.Name, StringComparer.Ordinal);
    }

    public static PermissionCatalog Build(IEnumerable<IPermissionDefinitionProvider> providers)
    {
        ArgumentNullException.ThrowIfNull(providers);

        var context = new PermissionDefinitionContext();
        foreach (var provider in providers)
        {
            provider.Define(context);
        }

        var groups = context.GetGroups()
            .OrderBy(group => group.Name, StringComparer.Ordinal)
            .ToArray();

        var seen = new Dictionary<string, string>(StringComparer.Ordinal);
        var permissions = new List<PermissionDefinition>();
        foreach (var group in groups)
        {
            foreach (var permission in group.GetAllPermissions()
                         .OrderBy(permission => permission.Name, StringComparer.Ordinal))
            {
                if (!IsValidName(permission.Name))
                {
                    throw new InvalidOperationException(
                        $"Permission name '{permission.Name}' in group '{group.Name}' violates the catalog grammar: " +
                        "'.'-separated ASCII identifier segments (segment <= 64 chars, total <= 256, ordinal).");
                }

                if (seen.TryGetValue(permission.Name, out var existingGroup))
                {
                    throw new InvalidOperationException(
                        $"Permission '{permission.Name}' is defined more than once (groups '{existingGroup}' and '{group.Name}').");
                }

                seen.Add(permission.Name, group.Name);
                permissions.Add(permission);
            }
        }

        return new PermissionCatalog(groups, permissions);
    }

    public bool Contains(PermissionName name) =>
        name.Value is { } value && _permissions.ContainsKey(value);

    public PermissionDefinition? GetOrNull(string name) => _permissions.GetValueOrDefault(name);

    public PermissionDefinition Get(string name)
    {
        var permission = GetOrNull(name);
        if (permission is null)
        {
            throw new InvalidOperationException($"Permission '{name}' not found.");
        }

        return permission;
    }

    public IReadOnlyList<PermissionDefinition> Permissions => _allPermissions;

    public IReadOnlyList<PermissionGroupDefinition> Groups => _groups;

    /// <summary>
    /// Catalog grammar: '.'-separated ASCII identifier segments (letter or underscore first,
    /// letters/digits/underscores after), each segment at most 64 chars, total at most 256.
    /// </summary>
    public static bool IsValidName(string name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > MaxNameLength)
        {
            return false;
        }

        var segmentLength = 0;
        for (var index = 0; index < name.Length; index++)
        {
            var character = name[index];
            if (character == '.')
            {
                if (segmentLength == 0)
                {
                    return false;
                }

                segmentLength = 0;
                continue;
            }

            var isValid = segmentLength == 0
                ? IsAsciiLetter(character) || character == '_'
                : IsAsciiLetter(character) || (character >= '0' && character <= '9') || character == '_';
            if (!isValid)
            {
                return false;
            }

            segmentLength++;
            if (segmentLength > MaxSegmentLength)
            {
                return false;
            }
        }

        return segmentLength > 0;
    }

    private static bool IsAsciiLetter(char character) =>
        (character >= 'a' && character <= 'z') || (character >= 'A' && character <= 'Z');
}
