using CrestCreates.Authorization.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace CrestCreates.Sample.AssetManagement.Host;

/// <summary>
/// Non-request execution scope of the golden scenario: MCP and Agent tool invocations run
/// in-process without an HTTP pipeline, so admission resolves through the same host resolver the
/// middleware uses and publishes the resulting frame for the duration of the action. This is the
/// only allowlisted non-request publisher; request pipelines keep the admission middleware as the
/// single decision point.
/// The frame is an AsyncLocal value: a change made after an await inside a helper never flows back
/// to the awaiting caller, so the action must run inside this scope (downward flow), never as a
/// returned <see cref="IDisposable"/> that the caller publishes itself.
/// </summary>
public static class AssetGoldenExecutionFrame
{
    public static Task<TResult> RunAsync<TResult>(
        IServiceProvider services,
        Func<Task<TResult>> action,
        CancellationToken cancellationToken = default)
        => GetScope(services).RunAsync(action, cancellationToken);

    public static Task RunAsync(
        IServiceProvider services,
        Func<Task> action,
        CancellationToken cancellationToken = default)
        => GetScope(services).RunAsync(action, cancellationToken);

    private static AssetExecutionFrameScope GetScope(IServiceProvider services)
        => services.GetRequiredService<AssetExecutionFrameScope>();
}

/// <summary>
/// DI-activatable form of <see cref="AssetGoldenExecutionFrame"/> for consumers that must not take
/// an <see cref="IServiceProvider"/> (generated outbox consumers) or the resolver/accessor types
/// directly (single-publisher admission guards).
/// </summary>
public sealed class AssetExecutionFrameScope(
    IExecutionFrameResolver frameResolver,
    IExecutionFrameAccessor frameAccessor)
{
    public async Task<TResult> RunAsync<TResult>(
        Func<Task<TResult>> action,
        CancellationToken cancellationToken = default)
    {
        var resolution = await frameResolver.ResolveAsync(
            ExecutionFrameResolutionContext.Default, cancellationToken);
        if (!resolution.Succeeded)
        {
            throw new InvalidOperationException(
                $"The golden execution identity was rejected during admission: {resolution.Rejection}.");
        }

        using var scope = frameAccessor.Change(resolution.Frame!);
        return await action();
    }

    public async Task RunAsync(Func<Task> action, CancellationToken cancellationToken = default)
    {
        var resolution = await frameResolver.ResolveAsync(
            ExecutionFrameResolutionContext.Default, cancellationToken);
        if (!resolution.Succeeded)
        {
            throw new InvalidOperationException(
                $"The golden execution identity was rejected during admission: {resolution.Rejection}.");
        }

        using var scope = frameAccessor.Change(resolution.Frame!);
        await action();
    }
}
