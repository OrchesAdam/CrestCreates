using System.Collections.Generic;
using CrestCreates.Authorization;
using CrestCreates.Authorization.Abstractions;

namespace CrestCreates.Application.Tests.Permissions;

internal static class PermissionKernelTestDefinitions
{
    public static PermissionDefinitionManager Create(params string[] permissionNames)
    {
        return new PermissionDefinitionManager(new IPermissionDefinitionProvider[]
        {
            new Provider(permissionNames)
        });
    }

    public static PermissionDefinitionManager CreateDefault()
    {
        return Create(
            "Books.View",
            "Ticket.Search",
            "CustomerPortal.Search",
            "HumanTask.Complete");
    }

    private sealed class Provider : IPermissionDefinitionProvider
    {
        private readonly IReadOnlyList<string> _names;

        public Provider(IReadOnlyList<string> names) => _names = names;

        public void Define(IPermissionDefinitionContext context)
        {
            var group = context.AddGroup("Tests");
            foreach (var name in _names)
            {
                group.AddPermission(name);
            }
        }
    }
}
