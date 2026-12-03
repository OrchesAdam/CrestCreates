namespace CrestCreates.Application.Contracts.DTOs.Permissions;

public class PermissionCatalogGroupDto
{
    public string Name { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public PermissionCatalogItemDto[] Permissions { get; set; } = System.Array.Empty<PermissionCatalogItemDto>();
}

public class PermissionCatalogItemDto
{
    public string Name { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string? Description { get; set; }

    /// <summary>HostOnly / Tenant / Both — the grant scopes this permission may be written in.</summary>
    public string AssignableScopes { get; set; } = string.Empty;
}
