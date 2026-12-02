using System;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.Domain.Shared.Permissions;
using CrestCreates.MultiTenancy.Abstract;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace CrestCreates.MultiTenancy.Middleware
{
    public class MultiTenancyMiddleware
    {
        private readonly RequestDelegate _next;
        private readonly ILogger<MultiTenancyMiddleware> _logger;

        public MultiTenancyMiddleware(
            RequestDelegate next,
            ILogger<MultiTenancyMiddleware> logger)
        {
            _next = next;
            _logger = logger;
        }

        public async Task InvokeAsync(
            HttpContext context,
            ICurrentTenant currentTenant,
            ITenantResolver tenantResolver)
        {
            if (ShouldSkipTenantResolution(context))
            {
                _logger.LogDebug("Tenant resolution skipped for endpoint {Path}", context.Request.Path);
                await _next(context);
                return;
            }

            var resolutionResult = await tenantResolver.ResolveAsync(context);

            if (resolutionResult.IsResolved && !string.IsNullOrEmpty(resolutionResult.TenantId))
            {
                _logger.LogDebug("Tenant resolved: {TenantId} by {ResolvedBy}", resolutionResult.TenantId, resolutionResult.ResolvedBy);

                using (await currentTenant.ChangeAsync(resolutionResult.TenantId))
                {
                    if (currentTenant.Tenant == null)
                    {
                        _logger.LogWarning("Tenant is unavailable: {TenantId}", resolutionResult.TenantId);
                        context.Response.StatusCode = StatusCodes.Status403Forbidden;
                        context.Response.ContentType = "application/json";
                        await context.Response.WriteAsync(JsonSerializer.Serialize(
                            new TenantErrorResponse(StatusCodes.Status403Forbidden, "租户不存在或已停用", context.TraceIdentifier),
                            TenantErrorJsonContext.Default.TenantErrorResponse));
                        return;
                    }

                    await _next(context);
                }
            }
            else if (resolutionResult.Error != null)
            {
                _logger.LogWarning("Tenant resolution failed: {ErrorCode} - {ErrorMessage}", resolutionResult.Error.Code, resolutionResult.Error.Message);

                if (resolutionResult.Error.Code is "TENANT_INACTIVE" or "TENANT_NOT_FOUND")
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    context.Response.ContentType = "application/json";
                    var message = resolutionResult.Error.Code == "TENANT_INACTIVE" ? "租户已停用" : "租户不存在或已停用";
                    await context.Response.WriteAsync(JsonSerializer.Serialize(
                        new TenantErrorResponse(StatusCodes.Status403Forbidden, message, context.TraceIdentifier),
                        TenantErrorJsonContext.Default.TenantErrorResponse));
                    return;
                }

                await _next(context);
            }
            else
            {
                _logger.LogDebug("No tenant resolved, continuing without tenant context");
                await _next(context);
            }
        }

        private static bool ShouldSkipTenantResolution(HttpContext context)
        {
            if (context.GetEndpoint()?.Metadata.GetMetadata<SkipTenantResolutionMetadata>() is not null)
            {
                return true;
            }

            return string.Equals(context.Request.Path.Value, "/health", StringComparison.OrdinalIgnoreCase);
        }
    }

    public class CompositeTenantResolver : ITenantResolver
    {
        private readonly ITenantResolver[] _resolvers;
        private readonly ILogger<CompositeTenantResolver> _logger;

        public CompositeTenantResolver(
            ITenantResolver[] resolvers,
            ILogger<CompositeTenantResolver> logger)
        {
            _resolvers = resolvers ?? throw new ArgumentNullException(nameof(resolvers));
            _logger = logger;
        }

        public async Task<TenantResolutionResult> ResolveAsync(HttpContext httpContext)
        {
            // A resolver that actually observed an identifier and failed (unknown/inactive tenant) is
            // terminal: falling through would silently run the request in the host tenant, which is the
            // exact fallback the tenant boundary must prevent.
            TenantResolutionResult? terminal = null;
            foreach (var resolver in _resolvers)
            {
                var result = await resolver.ResolveAsync(httpContext);
                if (result.IsResolved)
                {
                    _logger.LogDebug("Tenant resolved by {ResolverType}: {TenantId}",
                        resolver.GetType().Name, result.TenantId);
                    return result;
                }

                if (result.Error is { } error
                    && !string.Equals(error.Code, "TENANT_NOT_RESOLVED", StringComparison.Ordinal))
                {
                    terminal ??= result;
                }
            }

            return terminal ?? TenantResolutionResult.NotResolved("Composite");
        }
    }

    public class TenantBoundaryMiddleware
    {
        private readonly RequestDelegate _next;
        private readonly ILogger<TenantBoundaryMiddleware> _logger;

        public TenantBoundaryMiddleware(
            RequestDelegate next,
            ILogger<TenantBoundaryMiddleware> logger)
        {
            _next = next;
            _logger = logger;
        }

        public async Task InvokeAsync(
            HttpContext context,
            ICurrentTenant currentTenant,
            ICurrentUser currentUser)
        {
            if (!currentUser.IsAuthenticated)
            {
                await _next(context);
                return;
            }

            if (currentUser.IsSuperAdmin)
            {
                await _next(context);
                return;
            }

            // Skipping resolution alone does not make an endpoint tenant-independent.
            if (string.IsNullOrWhiteSpace(currentTenant.Id))
            {
                if (string.IsNullOrWhiteSpace(currentUser.TenantId) ||
                    context.GetEndpoint()?.Metadata.GetMetadata<SkipTenantResolutionMetadata>()
                        ?.AllowTenantPrincipalWithoutContext == true)
                {
                    await _next(context);
                    return;
                }

                _logger.LogWarning(
                    "Tenant boundary violation. User tenant: {UserTenantId}, current tenant is blank",
                    currentUser.TenantId);

                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                context.Response.ContentType = "application/json";
                await context.Response.WriteAsync(JsonSerializer.Serialize(
                    new TenantErrorResponse(StatusCodes.Status403Forbidden, "当前用户无权访问该租户上下文", context.TraceIdentifier),
                    TenantErrorJsonContext.Default.TenantErrorResponse));
                return;
            }

            if (string.IsNullOrWhiteSpace(currentUser.TenantId) ||
                TenantId.From(currentUser.TenantId) != TenantId.From(currentTenant.Id))
            {
                _logger.LogWarning(
                    "Tenant boundary violation. User tenant: {UserTenantId}, current tenant: {CurrentTenantId}",
                    currentUser.TenantId,
                    currentTenant.Id);

                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                context.Response.ContentType = "application/json";
                await context.Response.WriteAsync(JsonSerializer.Serialize(
                    new TenantErrorResponse(StatusCodes.Status403Forbidden, "当前用户无权访问该租户上下文", context.TraceIdentifier),
                    TenantErrorJsonContext.Default.TenantErrorResponse));
                return;
            }

            await _next(context);
        }
    }

    internal sealed record TenantErrorResponse(int Code, string Message, string TraceId);

    [JsonSerializable(typeof(TenantErrorResponse))]
    internal partial class TenantErrorJsonContext : JsonSerializerContext;
}
