using CrestCreates.Domain.Shared.Permissions;

namespace CrestCreates.Application.Contracts.DTOs.Permissions;

public class ResourceAclChangeDto
{
    public string ResourceType { get; set; } = string.Empty;
    public string ResourceId { get; set; } = string.Empty;
    public string PermissionName { get; set; } = string.Empty;
    public PermissionGrantProviderType SubjectKind { get; set; } = PermissionGrantProviderType.User;
    public string SubjectKey { get; set; } = string.Empty;
    public ResourceAclEffect Effect { get; set; } = ResourceAclEffect.Allow;
}
