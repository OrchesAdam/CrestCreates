using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Application.Contracts.DTOs.Permissions;
using CrestCreates.Application.Contracts.Interfaces;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.Domain.Shared.Attributes;

namespace CrestCreates.Application.Permissions;

[CrestService]
public class PermissionCatalogAppService : IPermissionCatalogAppService
{
    private readonly IPermissionDefinitionManager _permissionDefinitionManager;
    private readonly IPermissionChecker _permissionChecker;

    public PermissionCatalogAppService(
        IPermissionDefinitionManager permissionDefinitionManager,
        IPermissionChecker permissionChecker)
    {
        _permissionDefinitionManager = permissionDefinitionManager;
        _permissionChecker = permissionChecker;
    }

    public async Task<IReadOnlyList<PermissionCatalogGroupDto>> GetCatalogAsync(
        CancellationToken cancellationToken = default)
    {
        await _permissionChecker.CheckAsync(PermissionManagementPermissions.Read);

        return _permissionDefinitionManager.GetGroups()
            .Select(group => new PermissionCatalogGroupDto
            {
                Name = group.Name,
                DisplayName = group.DisplayName,
                Permissions = group.GetAllPermissions()
                    .OrderBy(permission => permission.Name, System.StringComparer.Ordinal)
                    .Select(permission => new PermissionCatalogItemDto
                    {
                        Name = permission.Name,
                        DisplayName = permission.DisplayName,
                        Description = permission.Description,
                        AssignableScopes = permission.AssignableScopes.ToString()
                    })
                    .ToArray()
            })
            .ToArray();
    }
}
