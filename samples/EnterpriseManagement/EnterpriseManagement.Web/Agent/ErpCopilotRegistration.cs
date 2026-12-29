using CrestCreates.Agent.Memory;
using CrestCreates.Agent.Orchestration;
using CrestCreates.Platform.Agent;
using CrestCreates.Platform.Agent.Runtime;
using EnterpriseManagement.Application.Contracts.Interfaces;
using EnterpriseManagement.Domain.Shared.AgentCopilot;
using EnterpriseManagement.Web.Approval;
using Microsoft.Extensions.DependencyInjection;

namespace EnterpriseManagement.Web.Agent;

public static class ErpCopilotRegistration
{
    public static IServiceCollection AddErpCopilotAgent(this IServiceCollection services)
    {
        services.AddCrestPlatformAgentRuntime(options =>
        {
            options.AgentId = "erp-copilot";
            options.Tools = ErpCopilotTools.Names;
            options.ModelTokenBudget = 20_000;
            options.ToolCallBudget = 10;
            options.MaxRounds = 8;
            options.MaxTokensPerRound = 2_000;
            options.RunTimeout = TimeSpan.FromMinutes(10);
        });
        services.AddCrestPlatformAgentHttp();
        services.AddAgentMemoryReadRuntime();
        services.AddScoped<IAgentChatModel, ErpCopilotModel>();
        services.AddScoped<ErpCopilotToolGovernor>();
        services.AddScoped<IAgentRunToolExecutor, ErpCopilotToolExecutor>();
        services.AddScoped<IAgentChatMemory, ErpCopilotMemory>();
        services.AddScoped<IAgentChatAccountability, ErpCopilotAccountability>();
        services.AddScoped<IAgentChatApprovalPolicy, ErpCopilotApprovalPolicy>();
        services.AddScoped<IAgentChatApprovalObserver, ErpAgentApprovalObserver>();
        services.AddScoped<IAgentApprovalGateway, ErpAgentApprovalGateway>();
        return services;
    }
}
