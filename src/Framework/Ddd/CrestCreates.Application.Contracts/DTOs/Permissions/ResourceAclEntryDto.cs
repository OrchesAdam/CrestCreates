using CrestCreates.Domain.Shared.Permissions;

namespace CrestCreates.Application.Contracts.DTOs.Permissions;

public class ResourceAclEntryDto
{
    public string ResourceType { get; set; } = string.Empty;
    public string ResourceId { get; set; } = string.Empty;
    public string PermissionName { get; set; } = string.Empty;
    public PermissionGrantProviderType SubjectKind { get; set; }
    public string SubjectKey { get; set; } = string.Empty;
    public ResourceAclEffect Effect { get; set; }
}
