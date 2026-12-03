using System.Collections.Generic;
using System.Threading.Tasks;
using CrestCreates.Core.Abstractions.Identity;

namespace CrestCreates.Authorization.Abstractions;

/// <summary>
/// Set-checks the current <see cref="ExecutionFrame"/> only. Implementations must not parse claims
/// or read an authorization store; admission facts (identity, tenant, super-admin, effective
/// permissions) enter the frame once at the boundary. A missing or anonymous frame denies.
/// </summary>
public interface IPermissionChecker
{
    Task<bool> IsGrantedAsync(PermissionName permissionName);
    Task<MultiplePermissionGrantResult> IsGrantedAsync(IReadOnlyCollection<PermissionName> permissionNames);
    Task CheckAsync(PermissionName permissionName);
}

public class MultiplePermissionGrantResult
{
    public Dictionary<PermissionName, bool> Result { get; }

    public MultiplePermissionGrantResult(Dictionary<PermissionName, bool>? result = null)
    {
        Result = result ?? new Dictionary<PermissionName, bool>();
    }

    public bool AllGranted => Result.Values.All(v => v);
    public bool AllProhibited => Result.Values.All(v => !v);
}
