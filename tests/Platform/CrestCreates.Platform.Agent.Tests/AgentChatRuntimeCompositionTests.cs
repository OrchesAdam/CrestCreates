using CrestCreates.Agent.Orchestration;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.Core.Abstractions.Identity;
using CrestCreates.MultiTenancy.Abstract;
using CrestCreates.Platform.Agent;
using CrestCreates.Platform.Agent.Runtime;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace CrestCreates.Platform.Agent.Tests;

public sealed class AgentChatRuntimeCompositionTests
{
    [Fact]
    public async Task Production_startup_fails_with_minimal_default_ports()
    {
        using var host = BuildHost(Environments.Production);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync());

        Assert.Contains("IAgentChatApprovalPolicy", exception.Message);
        Assert.Contains("IAgentExecutionStore", exception.Message);
        Assert.Contains("IAgentChatStore", exception.Message);
        Assert.Contains("IAgentChatMemory", exception.Message);
        Assert.Contains("IAgentChatAccountability", exception.Message);
    }

    [Fact]
    public async Task Development_startup_allows_minimal_default_ports()
    {
        using var host = BuildHost(Environments.Development);

        await host.StartAsync();
        await host.StopAsync();
    }

    [Fact]
    public async Task Production_startup_succeeds_when_host_replaces_required_ports()
    {
        using var host = BuildHost(Environments.Production, services =>
        {
            services.AddSingleton<IAgentChatApprovalPolicy, ExplicitApprovalPolicy>();
            services.AddSingleton<IAgentExecutionStore>(new DelegatingExecutionStore(new InMemoryAgentExecutionStore()));
            services.AddSingleton<IAgentChatStore>(new DelegatingChatStore(new InMemoryAgentChatStore()));
            services.AddSingleton<IAgentChatMemory, ExplicitMemory>();
            services.AddSingleton<IAgentChatAccountability, ExplicitAccountability>();
        });

        await host.StartAsync();
        await host.StopAsync();
    }

    private static IHost BuildHost(string environmentName, Action<IServiceCollection>? configure = null)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            EnvironmentName = environmentName
        });
        builder.Services.AddCrestPlatformAgentRuntime(options =>
        {
            options.AgentId = "composition-test";
            options.Tools = [];
        });
        builder.Services.AddSingleton<IAgentChatModel, UnusedChatModel>();
        builder.Services.AddSingleton<IAgentRunToolExecutor, UnusedToolExecutor>();
        builder.Services.AddSingleton<IPermissionChecker, AlwaysGrantedPermissionChecker>();
        builder.Services.AddSingleton<ICurrentUser, HostlessCurrentUser>();
        builder.Services.AddSingleton<ICurrentTenant, HostlessCurrentTenant>();
        configure?.Invoke(builder.Services);
        return builder.Build();
    }

    private sealed class HostlessCurrentUser : ICurrentUser
    {
        public string Id => string.Empty;
        public string UserName => string.Empty;
        public bool IsAuthenticated => false;
        public string TenantId => string.Empty;
        public string[] Roles => [];
        public Guid? OrganizationId => null;
        public IReadOnlyList<Guid> OrganizationIds => [];
        public int DataScopeValue => 0;
        public bool IsSuperAdmin => false;
        public string FindClaimValue(string claimType) => string.Empty;
        public string[] FindClaimValues(string claimType) => [];
        public bool IsInRole(string roleName) => false;
        public bool IsInOrganization(Guid orgId) => false;
    }

    private sealed class HostlessCurrentTenant : ICurrentTenant
    {
        public ITenantInfo? Tenant => null;
        public string? Id => null;
        public Task<IDisposable> ChangeAsync(string tenantId) => Task.FromResult<IDisposable>(NoopDisposable.Instance);
        public IDisposable Change(ITenantInfo? tenant) => NoopDisposable.Instance;
        public void SetTenantId(string tenantId)
        {
        }

        private sealed class NoopDisposable : IDisposable
        {
            public static NoopDisposable Instance { get; } = new();
            public void Dispose()
            {
            }
        }
    }

    private sealed class AlwaysGrantedPermissionChecker : IPermissionChecker
    {
        public Task<bool> IsGrantedAsync(PermissionName permissionName) => Task.FromResult(true);

        public Task<MultiplePermissionGrantResult> IsGrantedAsync(IReadOnlyCollection<PermissionName> permissionNames)
            => Task.FromResult(new MultiplePermissionGrantResult(
                permissionNames.ToDictionary(name => name, _ => true)));

        public Task CheckAsync(PermissionName permissionName) => Task.CompletedTask;
    }

    private sealed class UnusedChatModel : IAgentChatModel
    {
        public ValueTask<AgentChatModelTurn> ExecuteAsync(
            AgentChatModelTurnRequest request, CancellationToken cancellationToken)
            => throw new NotSupportedException();
    }

    private sealed class UnusedToolExecutor : IAgentRunToolExecutor
    {
        public ValueTask<AgentToolObservation> InvokeAsync(
            AgentRunContext context, Guid operationId, AgentToolSelection selection, CancellationToken cancellationToken)
            => throw new NotSupportedException();
    }

    private sealed class ExplicitApprovalPolicy : IAgentChatApprovalPolicy
    {
        public ValueTask<AgentChatApprovalRequest?> EvaluateAsync(
            AgentChatApprovalEvaluation evaluation, CancellationToken cancellationToken)
            => ValueTask.FromResult<AgentChatApprovalRequest?>(null);
    }

    private sealed class ExplicitMemory : IAgentChatMemory
    {
        public ValueTask<IReadOnlyList<string>> RecallAsync(
            AgentChatSessionRecord session, string task, CancellationToken cancellationToken)
            => ValueTask.FromResult<IReadOnlyList<string>>([]);

        public ValueTask RememberAsync(
            AgentChatSessionRecord session,
            Guid runId,
            AgentRunResult result,
            IReadOnlyList<AgentChatMessageRecord> messages,
            CancellationToken cancellationToken) => ValueTask.CompletedTask;
    }

    private sealed class ExplicitAccountability : IAgentChatAccountability
    {
        public ValueTask OnToolExecutedAsync(
            AgentChatSessionRecord session,
            Guid runId,
            int round,
            AgentToolSelection selection,
            AgentToolObservation observation,
            Guid? approvalId,
            CancellationToken cancellationToken) => ValueTask.CompletedTask;
    }

    private sealed class DelegatingExecutionStore(IAgentExecutionStore inner) : IAgentExecutionStore
    {
        public ValueTask<AgentExecutionSnapshot?> FindAsync(
            AgentExecutionKey key, CancellationToken cancellationToken)
            => inner.FindAsync(key, cancellationToken);

        public ValueTask<bool> TryCreateAsync(
            AgentExecutionSnapshot execution, CancellationToken cancellationToken)
            => inner.TryCreateAsync(execution, cancellationToken);

        public ValueTask<bool> TryReplaceAsync(
            AgentExecutionSnapshot execution, long expectedRevision, CancellationToken cancellationToken)
            => inner.TryReplaceAsync(execution, expectedRevision, cancellationToken);
    }

    private sealed class DelegatingChatStore(IAgentChatStore inner) : IAgentChatStore
    {
        public ValueTask<AgentChatSessionRecord> CreateSessionAsync(
            AgentChatSessionRecord session, CancellationToken cancellationToken = default)
            => inner.CreateSessionAsync(session, cancellationToken);

        public ValueTask<AgentChatSessionRecord?> GetSessionAsync(
            Guid sessionId, CancellationToken cancellationToken = default)
            => inner.GetSessionAsync(sessionId, cancellationToken);

        public ValueTask<IReadOnlyList<AgentChatSessionRecord>> ListSessionsAsync(
            string tenantId, string ownerId, CancellationToken cancellationToken = default)
            => inner.ListSessionsAsync(tenantId, ownerId, cancellationToken);

        public ValueTask UpdateSessionAsync(
            AgentChatSessionRecord session, CancellationToken cancellationToken = default)
            => inner.UpdateSessionAsync(session, cancellationToken);

        public ValueTask<AgentChatMessageRecord> AppendMessageAsync(
            AgentChatMessageRecord message, CancellationToken cancellationToken = default)
            => inner.AppendMessageAsync(message, cancellationToken);

        public ValueTask<IReadOnlyList<AgentChatMessageRecord>> ListMessagesAsync(
            Guid sessionId, CancellationToken cancellationToken = default)
            => inner.ListMessagesAsync(sessionId, cancellationToken);

        public ValueTask SaveApprovalAsync(
            AgentChatApprovalRecord approval, CancellationToken cancellationToken = default)
            => inner.SaveApprovalAsync(approval, cancellationToken);

        public ValueTask<AgentChatApprovalRecord?> GetApprovalAsync(
            Guid approvalId, CancellationToken cancellationToken = default)
            => inner.GetApprovalAsync(approvalId, cancellationToken);

        public ValueTask<IReadOnlyList<AgentChatApprovalRecord>> ListApprovalsAsync(
            Guid sessionId, CancellationToken cancellationToken = default)
            => inner.ListApprovalsAsync(sessionId, cancellationToken);

        public ValueTask<IReadOnlyList<AgentChatApprovalRecord>> ListPendingApprovalsAsync(
            string tenantId, CancellationToken cancellationToken = default)
            => inner.ListPendingApprovalsAsync(tenantId, cancellationToken);

        public ValueTask<AgentChatApprovalRecord?> FindApprovalAsync(
            Guid runId, int round, CancellationToken cancellationToken = default)
            => inner.FindApprovalAsync(runId, round, cancellationToken);
    }
}
