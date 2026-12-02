using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.Core.Abstractions.Identity;
using Moq;

namespace CrestCreates.Application.Tests.TestHelpers;

/// <summary>
/// Grants every permission so service-level admission passes; used by business-behavior
/// tests that are not exercising authorization decisions.
/// </summary>
public static class PermissivePermissionChecker
{
    public static IPermissionChecker Create()
    {
        var mock = new Mock<IPermissionChecker>();
        mock.Setup(checker => checker.CheckAsync(It.IsAny<PermissionName>()))
            .Returns(Task.CompletedTask);
        mock.Setup(checker => checker.IsGrantedAsync(It.IsAny<PermissionName>()))
            .Returns(Task.FromResult(true));
        mock.Setup(checker => checker.IsGrantedAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<PermissionName>()))
            .Returns(Task.FromResult(true));
        mock.Setup(checker => checker.IsGrantedAsync(It.IsAny<IReadOnlyCollection<PermissionName>>()))
            .Returns((IReadOnlyCollection<PermissionName> permissionNames) => Task.FromResult(AllGranted(permissionNames)));
        mock.Setup(checker => checker.IsGrantedAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<IReadOnlyCollection<PermissionName>>()))
            .Returns((ClaimsPrincipal _, IReadOnlyCollection<PermissionName> permissionNames) => Task.FromResult(AllGranted(permissionNames)));
        return mock.Object;
    }

    private static MultiplePermissionGrantResult AllGranted(IReadOnlyCollection<PermissionName> permissionNames)
        => new(permissionNames.Distinct().ToDictionary(name => name, _ => true));
}
