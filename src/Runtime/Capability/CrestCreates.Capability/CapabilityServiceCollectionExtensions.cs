using System.Diagnostics.CodeAnalysis;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.Capability.Abstractions;
using CrestCreates.Capability.Bootstrap;
using CrestCreates.Capability.Internal;
using CrestCreates.Capability.Middleware;
using CrestCreates.Metadata;
using CrestCreates.Metadata.Abstractions;
using CrestCreates.Metadata.Bootstrap;
using CrestCreates.MultiTenancy.Abstract;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace CrestCreates.Capability;

public static class CapabilityServiceCollectionExtensions
{
    public static IServiceCollection AddCapabilityPipeline(
        this IServiceCollection services,
        Action<CapabilityPipelineBuilder>? configure = null)
    {
        var builder = new CapabilityPipelineBuilder();

        builder.Use<AuditMiddleware>();           // Outermost — records all outcomes
        builder.Use<RateLimitMiddleware>();
        builder.Use<TenantMiddleware>();
        builder.Use<ContextRequirementMiddleware>();
        builder.Use<AuthorizationMiddleware>();
        builder.Use<ValidationMiddleware>();
        builder.Use<IdempotencyMiddleware>();
        builder.Use<MetricsMiddleware>();          // Wraps Handler
        builder.Use<EventPublishingMiddleware>();

        configure?.Invoke(builder);

        // Stable hash — required by CapabilityPipeline for descriptor hashing
        services.AddDescriptorStableHash();
        services.AddOptions<CapabilityPipelineOptions>();

        services.TryAddSingleton(builder);
        services.TryAddScoped<ICapabilityPipeline, CapabilityPipeline>();
        services.TryAddScoped<CapabilityExecutionContextAccessor>();
        services.TryAddScoped<ICapabilityExecutionContextAccessor>(sp =>
            sp.GetRequiredService<CapabilityExecutionContextAccessor>());
        services.TryAddScoped<ICapabilityAuthorizationService, PermissionCapabilityAuthorizationService>();
        services.TryAddTransient<AuditMiddleware>();       // New
        services.TryAddTransient<RateLimitMiddleware>();
        services.TryAddTransient<TenantMiddleware>();
        services.TryAddTransient<ContextRequirementMiddleware>();
        services.TryAddTransient<AuthorizationMiddleware>();
        services.TryAddTransient<ValidationMiddleware>();
        services.TryAddSingleton<ICapabilityInputValidationPolicy,
            AllowUnknownCapabilityInputPropertiesPolicy>();
        services.TryAddTransient<IdempotencyMiddleware>();
        services.TryAddTransient<MetricsMiddleware>();
        services.TryAddTransient<EventPublishingMiddleware>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IBootstrapValidator, CapabilityAccountabilityCompositionValidator>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, CapabilityAccountabilityCompositionValidator>());

        // Compatibility resolver for legacy generated providers. Explicitly
        // selected generated modules replace this registration with a Host-
        // owned resolver through their generated Apply(IServiceCollection)
        // method before the Host is built.
        //
        // New pattern: ICapabilityHandlerModule instances are collected and
        // the composed resolver is built from them in alphabetical order by Id.
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<ICapabilityHandlerModule>(
                LegacyCapabilityHandlerModule.Instance));

        services.TryAddSingleton<CapabilityHandlerResolver>(sp =>
        {
            var resolver = new CapabilityHandlerResolver();
            var modules = sp.GetServices<ICapabilityHandlerModule>()
                .OrderBy(m => m.Id, StringComparer.Ordinal)
                .ToList();
            foreach (var module in modules)
            {
                module.Apply(resolver);
            }
            return resolver;
        });

        services.TryAddSingleton<ICapabilityHandlerResolver>(sp =>
            sp.GetRequiredService<CapabilityHandlerResolver>());

        return services;
    }

    /// <summary>
    /// Registers a handler invoker for a capability name using a DelegateHandlerInvoker.
    /// Prefer using the source generator (HandlerInvokerSourceGenerator) which emits
    /// strongly-typed wrapper classes at compile time with zero reflection.
    /// </summary>
    public static IServiceCollection AddHandlerInvoker(
        this IServiceCollection services,
        string capabilityName,
        Func<object?, CancellationToken, Task<object?>> handler)
    {
        var invoker = new DelegateHandlerInvoker(handler);
        services.AddSingleton<ICapabilityHandlerInvoker>(invoker);
        return services;
    }

    public static IServiceCollection AddCapabilityRuntime(
        this IServiceCollection services)
    {
        services.AddCapabilityPipeline();

        // Explicit activation of the Capability assembly's dispatch-only local event membership
        // (the internal CapabilityEventEnvelope published by the first-party EventPublisher). No
        // scanning fallback: without this the first-party publisher would hit UnknownLocalEvent.
        CrestCreates.Generated.CrestCreates_Capability.LocalEventRegistrations.AddLocalEvents(services);

        // Dispatcher + Resolver
        services.TryAddScoped<ICapabilityDispatcher>(sp =>
            new CapabilityDispatcher(
                sp.GetRequiredService<ICapabilityResolver>(),
                sp.GetRequiredService<ICapabilityPipeline>(),
                sp.GetService<ITenantContext>(),
                sp.GetService<ICurrentUser>()));
        services.TryAddSingleton<ICapabilityResolver, DefaultCapabilityResolver>();
        services.TryAddSingleton<ICapabilityVersionResolver, DefaultCapabilityVersionResolver>();

        // Capability registry for descriptor-facing tooling. Handler dispatch itself is
        // registry-free; generated handlers register through CapabilityHandlerResolverProvider.
        services.TryAddSingleton<ICapabilityRegistry, CapabilityRegistry>();
        services.TryAddSingleton<IRegistryValidationEngine<CapabilityDescriptor>,
            RegistryValidationEngine<CapabilityDescriptor>>();

        // Generated modules are applied explicitly by their Add* extension.
        // The compatibility resolver above remains available only to legacy
        // generated consumers during migration and is never selected by the
        // Memory Tool module.

        // Relationship Extractor
        services.AddSingleton<IDescriptorRelationshipExtractor, CapabilityRelationshipExtractor>();

        return services;
    }

    /// <summary>
    /// Registers the descriptor-governance members of the Capability stack: the handler/schema
    /// bootstrap validators and the descriptor binding status contributor. This is deliberately
    /// opt-in because the members require the host to own a descriptor governance composition
    /// (<see cref="ICapabilityHandlerRegistry"/>, <see cref="IDescriptorLookup"/>,
    /// <c>ISchemaRegistry</c>). Hosts that only run the handler pipeline must not call it.
    /// </summary>
    public static IServiceCollection AddCapabilityDescriptorGovernance(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<IBootstrapValidator, CapabilityHandlerValidator>();
        services.AddSingleton<IBootstrapValidator, CapabilitySchemaValidator>();
        services.AddSingleton<IDescriptorBindingStatusContributor, CapabilityBindingStatusContributor>();
        return services;
    }

    /// <summary>
    /// Replaces the built-in permissive input-validation policy regardless of registration order.
    /// The host owns the policy choice; the framework owns the replacement semantics.
    /// </summary>
    public static IServiceCollection AddCapabilityInputValidationPolicy<
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TPolicy>(
        this IServiceCollection services)
        where TPolicy : class, ICapabilityInputValidationPolicy
    {
        ArgumentNullException.ThrowIfNull(services);
        services.Replace(ServiceDescriptor.Singleton<ICapabilityInputValidationPolicy, TPolicy>());
        return services;
    }

    [Obsolete("Compatibility-only append store. It is not an Accountability sink and does not participate in the runtime mainline.")]
    public static IServiceCollection AddInMemoryCapabilityAudit(this IServiceCollection services)
    {
        services.Replace(ServiceDescriptor.Singleton<ICapabilityAuditStore, InMemoryCapabilityAuditStore>());
        return services;
    }
}
