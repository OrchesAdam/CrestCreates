using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.MultiTenancy.Abstract;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace CrestCreates.AspNetCore.Authorization;

/// <summary>
/// The single admission point of the request pipeline: resolves the immutable execution frame
/// exactly once (authentication, tenant resolution, directory superadmin fact, effective
/// permission set) and rejects before any downstream handler runs. This middleware performs no
/// tenant or permission decisions of its own; the resolver remains the only decision source.
/// </summary>
public sealed class ExecutionFrameMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<ExecutionFrameMiddleware> _logger;

    public ExecutionFrameMiddleware(
        RequestDelegate next,
        ILogger<ExecutionFrameMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(
        HttpContext context,
        IExecutionFrameResolver frameResolver,
        IExecutionFrameAccessor frameAccessor)
    {
        var skipMetadata = context.GetEndpoint()?.Metadata.GetMetadata<SkipTenantResolutionMetadata>();
        var resolution = await frameResolver.ResolveAsync(
            new ExecutionFrameResolutionContext(
                IsTenantAgnosticEndpoint: skipMetadata is not null,
                AllowTenantPrincipalWithoutContext: skipMetadata?.AllowTenantPrincipalWithoutContext == true),
            context.RequestAborted);

        if (!resolution.Succeeded)
        {
            await WriteRejectionAsync(context, resolution.Rejection);
            return;
        }

        using (frameAccessor.Change(resolution.Frame))
        {
            await _next(context);
        }
    }

    private async Task WriteRejectionAsync(HttpContext context, ExecutionFrameRejection rejection)
    {
        var (statusCode, message) = rejection switch
        {
            ExecutionFrameRejection.IdentityNotActive
                => (StatusCodes.Status401Unauthorized, "身份未激活或不存在"),
            ExecutionFrameRejection.TenantBoundaryViolation
                => (StatusCodes.Status403Forbidden, "当前用户无权访问该租户上下文"),
            _ => (StatusCodes.Status403Forbidden, "准入被拒绝")
        };

        _logger.LogWarning(
            "Admission rejected with {Rejection} for {Path}", rejection, context.Request.Path);

        context.Response.StatusCode = statusCode;
        context.Response.ContentType = "application/json";
        await context.Response.WriteAsync(JsonSerializer.Serialize(
            new ExecutionFrameRejectionResponse(statusCode, message, context.TraceIdentifier),
            ExecutionFrameRejectionJsonContext.Default.ExecutionFrameRejectionResponse));
    }
}

internal sealed record ExecutionFrameRejectionResponse(int Code, string Message, string TraceId);

[JsonSerializable(typeof(ExecutionFrameRejectionResponse))]
internal partial class ExecutionFrameRejectionJsonContext : JsonSerializerContext;
