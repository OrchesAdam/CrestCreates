using CrestCreates.Authorization.Abstractions;
using CrestCreates.Capability.Abstractions;
using CrestCreates.Metadata.Abstractions.DescriptorCapability;
using CrestCreates.MultiTenancy.Abstract;

namespace CrestCreates.Capability.Middleware;

/// <summary>
/// Enforces the descriptor's context contract with the admission facts resolved once at the
/// request boundary. When an execution frame exists it is the only fact source; ambient
/// services remain only for non-HTTP capability fixtures that have no frame.
/// </summary>
public sealed class ContextRequirementMiddleware : ICapabilityPipelineMiddleware
{
    private readonly ICurrentTenant? _currentTenant;
    private readonly ICurrentUser? _currentUser;
    private readonly ITenantContext? _tenantContext;
    private readonly IExecutionFrameAccessor? _frameAccessor;

    public ContextRequirementMiddleware(
        ICurrentTenant? currentTenant = null,
        ICurrentUser? currentUser = null,
        ITenantContext? tenantContext = null,
        IExecutionFrameAccessor? frameAccessor = null)
    {
        _currentTenant = currentTenant;
        _currentUser = currentUser;
        _tenantContext = tenantContext;
        _frameAccessor = frameAccessor;
    }

    public async Task<CapabilityExecutionResult> InvokeAsync(
        CapabilityExecutionContext context,
        CapabilityPipelineDelegate next)
    {
        var frame = _frameAccessor?.Frame;

        if (context.ContextRequirement == CapabilityContextRequirement.Tenant)
        {
            var tenantId = frame is not null
                ? frame.TenantId?.Value
                : _currentTenant is not null ? _currentTenant.Id : _tenantContext?.CurrentTenantId;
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
                : _currentUser?.IsAuthenticated == true
                    || context.Principal?.Identity?.IsAuthenticated == true;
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