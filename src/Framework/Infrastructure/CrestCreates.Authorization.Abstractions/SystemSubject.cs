using System.Collections.Frozen;
using CrestCreates.Core.Abstractions.Identity;
using CrestCreates.Domain.Shared.Permissions;

namespace CrestCreates.Authorization.Abstractions;

/// <summary>
/// Explicit service principal for non-request execution (background jobs, outbox consumers).
/// Permissions are declared up front and are never widened by a super-admin bypass; the subject
/// identity is stable and auditable as <c>actor=system</c>.
/// </summary>
public sealed class SystemSubject
{
    public const string AuthenticationProviderName = "system";

    private readonly FrozenSet<PermissionName> _permissions;

    public SystemSubject(string serviceId, IEnumerable<PermissionName> permissions)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceId);
        ArgumentNullException.ThrowIfNull(permissions);

        ServiceId = serviceId.Trim();
        SubjectId = new SubjectId($"system:{ServiceId}");
        _permissions = permissions.ToFrozenSet();
    }

    /// <summary>Stable job/consumer identity (for example <c>erp.job.low-stock-scan</c>).</summary>
    public string ServiceId { get; }

    public SubjectId SubjectId { get; }

    public IReadOnlySet<PermissionName> Permissions => _permissions;

    public bool IsGranted(PermissionName permissionName) => _permissions.Contains(permissionName);
}
