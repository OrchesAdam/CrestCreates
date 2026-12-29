using CrestCreates.Agent.Orchestration;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.Generated.HttpProjection;
using CrestCreates.Platform.Agent.Contracts;
using CrestCreates.Platform.Agent.Runtime;
using CrestCreates.Platform.Agent.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace CrestCreates.Platform.Agent;

public static class AgentChatServiceCollectionExtensions
{
    /// <summary>
    /// Registers the framework Agent chat runtime. Hosts supply <see cref="IAgentChatModel"/> and
    /// <see cref="IAgentRunToolExecutor"/> (business model + tool catalog stay in the host) and may
    /// replace <see cref="IAgentChatApprovalPolicy"/>/<see cref="IAgentChatApprovalObserver"/>,
    /// <see cref="IAgentExecutionStore"/>, or <see cref="IAgentChatStore"/>.
    /// </summary>
    public static IServiceCollection AddCrestPlatformAgentRuntime(
        this IServiceCollection services, Action<AgentChatRuntimeOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddOptions<AgentChatRuntimeOptions>();
        if (configure is not null)
        {
            services.Configure(configure);
        }

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IAgentExecutionStore, InMemoryAgentExecutionStore>();
        services.TryAddSingleton<IAgentChatStore, InMemoryAgentChatStore>();
        services.TryAddSingleton<AgentChatEventHub>();
        services.TryAddSingleton(sp => new AgentRunCoordinator(
            sp.GetRequiredService<IAgentExecutionStore>(), sp.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton<IAgentChatApprovalPolicy, NeverAgentChatApprovalPolicy>();
        services.TryAddSingleton<IAgentChatApprovalObserver, NoopAgentChatApprovalObserver>();
        services.TryAddSingleton<IAgentChatMemory, NoopAgentChatMemory>();
        services.TryAddSingleton<IAgentChatAccountability, NoopAgentChatAccountability>();
        services.TryAddEnumerable(
            ServiceDescriptor.Transient<IPermissionDefinitionProvider, AgentChatPermissionDefinitionProvider>());
        services.TryAddScoped<IAgentChatTurnDriver, AgentChatTurnRunner>();
        services.TryAddScoped<IAgentChatApprovalService, AgentChatApprovalCoordinator>();
        services.TryAddScoped<IAgentChatAppService, AgentChatAppService>();
        services.TryAddScoped<IAgentChatApprovalAppService, AgentChatApprovalAppService>();
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IHostedService, AgentChatRuntimeCompositionValidator>());
        return services;
    }

    /// <summary>
    /// Activates the generated REST projection (api/agent-sessions, api/agent-approvals). Hosts call
    /// this alongside AddCapabilityRuntime/AddCrestCapabilityEndpoints/MapCrestCapabilityEndpoints.
    /// </summary>
    public static IServiceCollection AddCrestPlatformAgentHttp(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return GeneratedAppServiceHttpActivation_CrestCreates_002EPlatform_002EAgent
            .AddGeneratedAppServiceHttp(services);
    }
}
