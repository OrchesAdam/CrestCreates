using CrestCreates.Application.Contracts.Interfaces;
using CrestCreates.Authorization.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace CrestCreates.Application.Organization;

public static class OrganizationManagementServiceCollectionExtensions
{
    public static IServiceCollection AddOrganizationManagement(this IServiceCollection services)
    {
        services.TryAddScoped<IOrganizationAppService, OrganizationAppService>();
        services.TryAddEnumerable(
            ServiceDescriptor.Transient<IPermissionDefinitionProvider, OrganizationManagementPermissionDefinitionProvider>());
        return services;
    }
}
