using CrestCreates.Authorization.Abstractions;
using CrestCreates.MultiTenancy.Abstract;
using CrestCreates.Platform.Agent.Contracts;
using CrestCreates.Platform.Agent.Runtime;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace CrestCreates.Platform.Agent.Http;

/// <summary>
/// SSE sidecar of the generated chat REST surface. Consumers stream with an Authorization header
/// (fetch + ReadableStream); the stream carries message/run/approval events of one session.
/// </summary>
public static class AgentChatEventEndpoints
{
    public static IEndpointRouteBuilder MapCrestPlatformAgentEvents(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        endpoints.MapGet("/api/agent-sessions/{sessionId:guid}/events",
            async (Guid sessionId, HttpContext http, AgentChatEventHub hub, IAgentChatStore store,
                IPermissionChecker permissionChecker, ICurrentUser currentUser, ICurrentTenant currentTenant) =>
            {
                await permissionChecker.CheckAsync(AgentChatPermissions.SessionSearch);
                var tenantId = currentTenant.Id;
                var session = await store.GetSessionAsync(sessionId, http.RequestAborted);
                if (session is null || string.IsNullOrWhiteSpace(tenantId)
                    || !string.Equals(session.TenantId, tenantId, StringComparison.Ordinal)
                    || !string.Equals(session.OwnerId, currentUser.Id, StringComparison.Ordinal))
                {
                    http.Response.StatusCode = StatusCodes.Status404NotFound;
                    return;
                }

                http.Response.ContentType = "text/event-stream";
                http.Response.Headers.CacheControl = "no-cache";
                http.Response.Headers["X-Accel-Buffering"] = "no";
                var cancellationToken = http.RequestAborted;
                await using var subscription = hub.Subscribe(sessionId);
                try
                {
                    await WriteAsync(http, ": connected\n\n", cancellationToken);
                    while (!cancellationToken.IsCancellationRequested)
                    {
                        using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                        idle.CancelAfter(TimeSpan.FromSeconds(15));
                        bool available;
                        try
                        {
                            available = await subscription.Reader.WaitToReadAsync(idle.Token);
                        }
                        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                        {
                            await WriteAsync(http, ": ping\n\n", cancellationToken);
                            continue;
                        }

                        if (!available)
                        {
                            break;
                        }

                        while (subscription.Reader.TryRead(out var chatEvent))
                        {
                            await WriteAsync(http,
                                $"event: {chatEvent.Type}\ndata: {chatEvent.DataJson}\n\n", cancellationToken);
                        }
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                }
            }).RequireAuthorization();
        return endpoints;
    }

    private static async Task WriteAsync(HttpContext http, string text, CancellationToken cancellationToken)
    {
        await http.Response.WriteAsync(text, cancellationToken);
        await http.Response.Body.FlushAsync(cancellationToken);
    }
}
