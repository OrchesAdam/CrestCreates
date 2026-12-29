using CrestCreates.Accountability.Bootstrap;
using CrestCreates.Application.Settings;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.Capability;
using CrestCreates.Capability.Abstractions;
using CrestCreates.Capability.Middleware;
using CrestCreates.Data.Abstractions;
using CrestCreates.Domain.Repositories;
using CrestCreates.Domain.Repositories.Permission;
using CrestCreates.Domain.Settings;
using CrestCreates.Domain.Shared.DataFilter;
using CrestCreates.DynamicApi;
using CrestCreates.Metadata.Abstractions.Bootstrap;
using CrestCreates.Metadata.Abstractions.DescriptorBinding;
using CrestCreates.MultiTenancy.Abstract;
using CrestCreates.Validation.Modules;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SaaSHelpdesk.Application.Contracts.Interfaces;
using SaaSHelpdesk.Application.Services;
using SaaSHelpdesk.Domain.Entities;
using SaaSHelpdesk.Domain.Repositories;
using SaaSHelpdesk.Domain.Settings;

namespace CrestCreates.TicketHttpProjection.AotFixture;

/// <summary>
/// The fixture's complete service composition. Program and the metadata-rejection probe both use
/// this exact registration; only the JSON resolver chain differs in the negative probe.
/// </summary>
public static class TicketFixtureComposition
{
    public static IServiceCollection AddTicketFixture(
        this IServiceCollection services,
        bool registerPermissionCatalog = true)
    {
        services.AddCapabilityRuntime();
        services.AddAccountability();
        // Non-HTTP-projection fixture intentionally supplies ambient identity instead of an execution frame.
        services.Configure<CapabilityPipelineOptions>(options =>
            options.AllowAmbientContextWithoutExecutionFrame = true);
        services.RemoveAll<ValidationMiddleware>();
        services.RemoveAll<IBootstrapValidator>();
        services.RemoveAll<IDescriptorBindingStatusContributor>();
        services.AddSingleton(new CapabilityPipelineBuilder()
            .Use<ContextRequirementMiddleware>()
            .Use<AuthorizationMiddleware>());
        services.AddCrestCompatibilityProjection();

        // §6 declaration closure: the real frozen catalog over the Helpdesk declarations joins the
        // real map-time validation. The negative probe drops the provider so closure must fail startup.
        services.TryAddSingleton<IPermissionDefinitionManager, CrestCreates.Authorization.PermissionDefinitionManager>();
        if (registerPermissionCatalog)
        {
            services.AddTransient<IPermissionDefinitionProvider, SaaSHelpdesk.Application.Authorization.HelpdeskPermissionDefinitionProvider>();
        }

        TicketActivation.Add(services);

        services.AddSingleton<TicketBusinessObserver>();
        services.AddSingleton<TicketMemoryStore>();
        services.AddSingleton<MemoryTicketRepository>();
        services.AddSingleton<ITicketRepository>(provider => provider.GetRequiredService<MemoryTicketRepository>());
        services.AddSingleton<ICrestRepositoryBase<Ticket, Guid>>(provider => provider.GetRequiredService<MemoryTicketRepository>());
        services.AddSingleton<MemorySlaPolicyRepository>();
        services.AddSingleton<ICrestRepositoryBase<SLAPolicy, Guid>>(provider => provider.GetRequiredService<MemorySlaPolicyRepository>());
        services.AddSingleton<MemoryCustomerRepository>();
        services.AddSingleton<ICrestRepositoryBase<Customer, Guid>>(provider => provider.GetRequiredService<MemoryCustomerRepository>());
        services.AddScoped<SaaSHelpdesk.Domain.Services.CustomerEligibilityChecker>();

        // The formal Setting Management chain as the real host composes it; only the persistence
        // leaf and the host-context/value-protection seams are fixture-local.
        services.AddSettingManagement();
        services.AddSettingDefinitionProvider<HelpdeskSettingDefinitionProvider>();
        services.AddSingleton<ISettingRepository, MemorySettingRepository>();
        services.AddSingleton<IUserRepository, FixtureUserRepository>();
        services.AddSingleton<ISettingEncryptionService, FixtureSettingEncryptionService>();
        services.AddSingleton<ICurrentTenant, FixtureCurrentTenant>();

        services.AddScoped<TicketAppService>();
        services.AddScoped<ITicketAppService>(provider => new CountingTicketAppService(
            provider.GetRequiredService<TicketAppService>(),
            provider.GetRequiredService<TicketBusinessObserver>()));
        if (string.Equals(
                Environment.GetEnvironmentVariable("CREST_TICKET_GATE_MUTATION"),
                "late-validation",
                StringComparison.Ordinal))
        {
            services.AddScoped<IValidationService, SkippingValidationService>();
        }
        else
        {
            services.AddScoped<IValidationService, ValidationService>();
        }
        services.Configure<Microsoft.AspNetCore.Http.Json.JsonOptions>(options =>
            options.SerializerOptions.TypeInfoResolverChain.Add(TicketFailureJsonContext.Default));

        // Generated endpoints that inherit capability permissions carry endpoint authorization
        // metadata; a host must provide the authentication/authorization middleware pair.
        services.AddAuthorization();
        services.AddAuthentication(TicketFixtureAuthenticationHandler.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, TicketFixtureAuthenticationHandler>(
                TicketFixtureAuthenticationHandler.SchemeName, _ => { });

        services.AddSingleton<IPermissionChecker, FixturePermissionChecker>();
        services.AddSingleton<ICurrentUser, FixtureCurrentUser>();
        services.AddSingleton<IDataPermissionFilter, IdentityDataPermissionFilter>();
        services.AddSingleton<CrestCreates.Capability.Abstractions.ICapabilityExceptionClassifier, TicketExceptionClassifier>();
        services.AddSingleton<ICapabilityEndpointFailurePresenter, TicketEndpointFailurePresenter>();

        services.AddUnitOfWork(OrmProvider.EfCore);
        services.AddUnitOfWorkProvider(
            OrmProvider.EfCore,
            static provider => provider.GetRequiredService<MemoryTicketUnitOfWork>(),
            supportsRequiresNew: false,
            capabilities: new UnitOfWorkProviderCapabilities
            {
                SupportsTransactions = true,
                PromptTerminationOnAbandon = true,
                DiscardUncommittedOnAbandon = true,
            });
        services.AddScoped<MemoryTicketUnitOfWork>();

        services.AddLogging();
        return services;
    }
}
