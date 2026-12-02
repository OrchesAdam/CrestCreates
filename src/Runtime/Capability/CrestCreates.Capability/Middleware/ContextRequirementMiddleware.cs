using CrestCreates.Authorization.Abstractions;
using CrestCreates.Capability.Abstractions;
using CrestCreates.Metadata.Abstractions.DescriptorCapability;
using CrestCreates.MultiTenancy.Abstract;

namespace CrestCreates.Capability.Middleware;

/// <summary>
/// Enforces the descriptor's context contract with the tenant resolved by the host before authorization.
/// </summary>
public sealed class ContextRequirementMiddleware : ICapabilityPipelineMiddleware
{
    private readonly ICurrentTenant? _currentTenant;
    private readonly ICurrentUser? _currentUser;
    private readonly ITenantContext? _tenantContext;

    public ContextRequirementMiddleware(
        ICurrentTenant? currentTenant = null,
        ICurrentUser? currentUser = null,
        ITenantContext? tenantContext = null)
    {
        _currentTenant = currentTenant;
        _currentUser = currentUser;
        _tenantContext = tenantContext;
    }

    public async Task<CapabilityExecutionResult> InvokeAsync(
        CapabilityExecutionContext context,
        CapabilityPipelineDelegate next)
    {
        if (context.ContextRequirement == CapabilityContextRequirement.Tenant)
        {
            var tenantId = _currentTenant is not null ? _currentTenant.Id : _tenantContext?.CurrentTenantId;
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
            var authenticated = _currentUser?.IsAuthenticated == true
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