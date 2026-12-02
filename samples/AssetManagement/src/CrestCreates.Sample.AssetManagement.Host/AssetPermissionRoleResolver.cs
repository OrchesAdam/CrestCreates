using CrestCreates.Authorization.Abstractions;
using CrestCreates.Domain.Shared.Permissions;

namespace CrestCreates.Sample.AssetManagement.Host;

/// <summary>
/// The golden host models its four pseudo-roles as fixed catalog identities. Role names only
/// enter authorization here; grants are keyed by <see cref="RoleId"/>.
/// </summary>
public sealed class AssetPermissionRoleResolver : IPermissionRoleResolver
{
    public static readonly RoleId AssetUserRole = RoleId.Parse("a55e7001-0000-4000-8000-000000000001");
    public static readonly RoleId AssetManagerRole = RoleId.Parse("a55e7001-0000-4000-8000-000000000002");
    public static readonly RoleId QualityRole = RoleId.Parse("a55e7001-0000-4000-8000-000000000003");
    public static readonly RoleId MesEvidenceRole = RoleId.Parse("a55e7001-0000-4000-8000-000000000004");

    public static readonly string AssetUserName = "asset-user";
    public static readonly string AssetManagerName = "asset-manager";

    private static readonly Dictionary<string, RoleId> RolesByName = new(StringComparer.Ordinal)
    {
        [AssetUserName] = AssetUserRole,
        [AssetManagerName] = AssetManagerRole,
        [ProductionRelease.AssetProductionDescriptors.QualityRole] = QualityRole,
        [ProductionRelease.AssetProductionDescriptors.MesEvidenceRole] = MesEvidenceRole
    };

    public Task<RoleId?> ResolveRoleIdAsync(string roleName, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(roleName))
        {
            return Task.FromResult<RoleId?>(null);
        }

        return Task.FromResult(RolesByName.TryGetValue(roleName.Trim(), out var roleId)
            ? roleId
            : (RoleId?)null);
    }
}
