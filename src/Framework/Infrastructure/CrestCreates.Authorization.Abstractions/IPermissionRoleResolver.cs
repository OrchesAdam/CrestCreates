using CrestCreates.Domain.Shared.Permissions;

namespace CrestCreates.Authorization.Abstractions;

/// <summary>
/// The single name-to-identity entrance for role grants. Role names only enter here;
/// authorization keys are always <see cref="RoleId"/>.
/// </summary>
public interface IPermissionRoleResolver
{
    Task<RoleId?> ResolveRoleIdAsync(string roleName, CancellationToken cancellationToken = default);
}
