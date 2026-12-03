using System;
using CrestCreates.Core.Abstractions.Identity;
using CrestCreates.Domain.Shared.Permissions;

namespace CrestCreates.Authorization.Abstractions;

public sealed class PermissionGrantInfo
{
    public PermissionName PermissionName { get; init; }
    public SubjectRef Subject { get; init; }
    public PermissionGrantScope Scope { get; init; }
    public TenantId? TenantId { get; init; }

    /// <summary>
    /// Optional UTC expiry. A grant past its expiry is not evaluated.
    /// </summary>
    public DateTime? ExpiresAt { get; init; }
}
