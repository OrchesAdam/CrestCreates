using System.Collections.Generic;
using System.Security.Claims;
using System.Threading.Tasks;
using CrestCreates.Core.Abstractions.Identity;

namespace CrestCreates.Authorization.Abstractions;

public interface IPermissionChecker
{
    Task<bool> IsGrantedAsync(PermissionName permissionName);
    Task<bool> IsGrantedAsync(ClaimsPrincipal principal, PermissionName permissionName);
    Task<MultiplePermissionGrantResult> IsGrantedAsync(IReadOnlyCollection<PermissionName> permissionNames);
    Task<MultiplePermissionGrantResult> IsGrantedAsync(ClaimsPrincipal principal, IReadOnlyCollection<PermissionName> permissionNames);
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
