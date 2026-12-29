using System.Diagnostics.CodeAnalysis;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.Caching;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace CrestCreates.Authorization;

public static class AuthorizationServiceCollectionExtensions
{
    public static IServiceCollection AddCrestAuthorization(this IServiceCollection services)
    {
        services.AddCrestCaching();
        services.TryAddSingleton<IHttpContextAccessor, HttpContextAccessor>();
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<PermissionEvaluationCache>();
        services.TryAddSingleton<IPermissionDefinitionManager, PermissionDefinitionManager>();
        services.TryAddScoped<ICurrentPrincipalAccessor, CurrentPrincipalAccessor>();
        // Singleton: the AsyncLocal frame must survive child DI scopes (requiresNew units of work)
        // within one request execution; a scoped registration would hand child scopes an empty holder.
        services.TryAddSingleton<IExecutionFrameAccessor, ExecutionFrameAccessor>();
        services.TryAddSingleton<ISystemSubjectExecutionScope, SystemSubjectExecutionScope>();
        services.TryAddScoped<IExecutionFrameResolver, ExecutionFrameResolver>();
        services.TryAddScoped<ICurrentUser, CurrentUser>();
        services.TryAddScoped<TenantPermissionScopeValidator>();
        services.TryAddScoped<IPermissionChecker, PermissionChecker>();
        services.TryAddScoped<IPermissionRoleResolver, RoleRepositoryPermissionRoleResolver>();
        services.TryAddScoped<IPermissionGrantStore, PermissionGrantStore>();
        services.TryAddScoped<IPermissionGrantManager, PermissionGrantManager>();
        services.TryAddScoped<IPermissionGrantPurgeService, PermissionGrantPurgeService>();
        services.TryAddSingleton<IPermissionGrantAuditSink, NullPermissionGrantAuditSink>();
        services.TryAddSingleton<IPermissionDecisionAuditSink, NullPermissionDecisionAuditSink>();
        services.TryAddSingleton<IResourceAclAuditSink, NullResourceAclAuditSink>();
        services.TryAddScoped<IResourceAclStore, ResourceAclStore>();
        services.TryAddScoped<IResourceAclManager, ResourceAclManager>();
        services.TryAddSingleton<ResourceAuthorizationRegistry>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, ResourceAuthorizationRegistryStartupValidator>());
        services.TryAddScoped<IResourceAuthorizationService, ResourceAuthorizationService>();

        services.AddAuthorization();

        return services;
    }

    public static IServiceCollection AddPermissionDefinitionProvider<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TProvider>(this IServiceCollection services)
        where TProvider : class, IPermissionDefinitionProvider
    {
        services.AddTransient<IPermissionDefinitionProvider, TProvider>();
        return services;
    }

    public static IServiceCollection AddResourceAuthorizationDefinitionProvider<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TProvider>(this IServiceCollection services)
        where TProvider : class, IResourceAuthorizationDefinitionProvider
    {
        services.AddTransient<IResourceAuthorizationDefinitionProvider, TProvider>();
        return services;
    }

    /// <summary>
    /// Registers one policy type that a composition-time definition declares through
    /// <c>WithPolicy</c>. Registration is code, not configuration: the frozen definition decides
    /// which (resource type, permission) pairs consult the policy.
    /// </summary>
    public static IServiceCollection AddResourceAuthorizationPolicy<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TPolicy>(this IServiceCollection services)
        where TPolicy : class, IResourceAuthorizationPolicy
    {
        services.AddScoped<TPolicy>();
        return services;
    }

    /// <summary>
    /// Registers one resource attribute snapshot provider that a <c>Policy</c>-mode definition
    /// declares through <c>WithAttributeProvider</c>.
    /// </summary>
    public static IServiceCollection AddResourceAttributeProvider<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TProvider>(this IServiceCollection services)
        where TProvider : class, IResourceAttributeProvider
    {
        services.AddScoped<TProvider>();
        return services;
    }
}
