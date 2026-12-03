using System;
using CrestCreates.Domain.Shared.Permissions;

namespace CrestCreates.Application.Contracts.DTOs.Permissions;

public class PermissionGrantChangeDto
{
    public string PermissionName { get; set; } = string.Empty;
    public PermissionGrantScope Scope { get; set; } = PermissionGrantScope.Global;
    public string? TenantId { get; set; }

    /// <summary>Optional UTC expiry; when omitted the grant is permanent.</summary>
    public DateTime? ExpiresAt { get; set; }
}
