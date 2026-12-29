using CrestCreates.Authorization.Abstractions;
using CrestCreates.Capability.Abstractions;
using CrestCreates.Metadata.Abstractions.DescriptorCapability;
using CrestCreates.MultiTenancy.Abstract;
using Microsoft.Extensions.Options;

namespace CrestCreates.Capability.Middleware;

/// <summary>
/// Enforces the descriptor's context contract with the admission facts resolved once at the
/// request boundary. When an execution frame exists it is the only fact source; a missing frame
/// fails closed unless a non-HTTP fixture explicitly opted in to ambient fallback.
/// </summary>
public sealed class ContextRequirementMiddleware : ICapabilityPipelineMiddleware
{
    private readonly ICurrentTenant? _currentTenant;
    private readonly ICurrentUser? _currentUser;
    private readonly ITenantContext? _tenantContext;
    private readonly IExecutionFrameAccessor? _frameAccessor;
    private readonly bool _allowAmbientWithoutFrame;

    public ContextRequirementMiddleware(
        ICurrentTenant? currentTenant = null,
        ICurrentUser? currentUser = null,
        ITenantContext? tenantContext = null,
        IExecutionFrameAccessor? frameAccessor = null,
        IOptions<CapabilityPipelineOptions>? options = null)
    {
        _currentTenant = currentTenant;
        _currentUser = currentUser;
        _tenantContext = tenantContext;
        _frameAccessor = frameAccessor;
        _allowAmbientWithoutFrame = options?.Value.AllowAmbientContextWithoutExecutionFrame == true;
    }

    public async Task<CapabilityExecutionResult> InvokeAsync(
        CapabilityExecutionContext context,
        CapabilityPipelineDelegate next)
    {
        var frame = _frameAccessor?.Frame;
        var useAmbient = frame is null && _allowAmbientWithoutFrame;

        if (context.ContextRequirement == CapabilityContextRequirement.Tenant)
        {
            var tenantId = frame is not null
                ? frame.TenantId?.Value
                : useAmbient
                    ? _currentTenant is not null ? _currentTenant.Id : _tenantContext?.CurrentTenantId
                    : null;
            if (string.IsNullOrWhiteSpace(tenantId))
            {
                return CapabilityExecutionResult.Failure(
                    "CAPABILITY_CONTEXT_REQUIRED",
                    $"Capability '{context.CapabilityName}' requires a resolved tenant context.",
                    TimeSpan.Zero);
            }

            context.TenantId = tenantId;
        }

        if (context.IdentityRequirement == CapabilityIdentityRequirement.Authenticated)
        {
            var authenticated = frame is not null
                ? frame.IsAuthenticated
                : useAmbient && (_currentUser?.IsAuthenticated == true
                    || context.Principal?.Identity?.IsAuthenticated == true);
            if (!authenticated)
            {
                return CapabilityExecutionResult.Failure(
                    "UNAUTHORIZED",
                    $"Capability '{context.CapabilityName}' requires an authenticated identity.",
                    TimeSpan.Zero);
            }
        }

        return await next(context).ConfigureAwait(false);
    }
}