using CrestCreates.Agent.Orchestration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace CrestCreates.Platform.Agent.Runtime;

/// <summary>
/// Minimal runtime defaults (in-memory stores, never-approve policy, no-op hooks) exist for
/// development and tests. Production hosts must replace them explicitly; this startup check makes
/// a missing or default registration fail before the host serves requests.
/// </summary>
internal sealed class AgentChatRuntimeCompositionValidator(
    IHostEnvironment environment,
    IServiceProvider services) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (!environment.IsProduction())
        {
            return Task.CompletedTask;
        }

        var violations = new List<string>();
        if (services.GetRequiredService<IAgentChatApprovalPolicy>() is NeverAgentChatApprovalPolicy)
        {
            violations.Add("IAgentChatApprovalPolicy must be replaced with an explicit host policy");
        }

        if (services.GetRequiredService<IAgentExecutionStore>() is InMemoryAgentExecutionStore)
        {
            violations.Add("IAgentExecutionStore must use a durable non-in-memory implementation");
        }

        if (services.GetRequiredService<IAgentChatStore>() is InMemoryAgentChatStore)
        {
            violations.Add("IAgentChatStore must use a durable non-in-memory implementation");
        }

        if (services.GetRequiredService<IAgentChatMemory>() is NoopAgentChatMemory)
        {
            violations.Add("IAgentChatMemory must be replaced with a non-no-op implementation");
        }

        if (services.GetRequiredService<IAgentChatAccountability>() is NoopAgentChatAccountability)
        {
            violations.Add("IAgentChatAccountability must be replaced with a non-no-op implementation");
        }

        if (violations.Count > 0)
        {
            throw new InvalidOperationException(
                "Agent chat runtime production composition is incomplete: "
                + string.Join("; ", violations)
                + ". Minimal in-memory/never-approve/no-op registrations are for Development/Testing only.");
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
