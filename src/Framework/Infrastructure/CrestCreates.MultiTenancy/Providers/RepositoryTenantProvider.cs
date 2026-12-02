using System;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Domain.Repositories.Permission;
using CrestCreates.MultiTenancy.Abstract;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CrestCreates.MultiTenancy.Providers;

public class RepositoryTenantProvider : ITenantProvider
{
    private readonly IServiceScopeFactory _serviceScopeFactory;
    private readonly ILogger<RepositoryTenantProvider> _logger;
    private readonly ICurrentUnitOfWorkExecutionTokenAccessor? _unitOfWorkTokenAccessor;

    public RepositoryTenantProvider(
        IServiceScopeFactory serviceScopeFactory,
        ILogger<RepositoryTenantProvider> logger,
        ICurrentUnitOfWorkExecutionTokenAccessor? unitOfWorkTokenAccessor = null)
    {
        _serviceScopeFactory = serviceScopeFactory;
        _logger = logger;
        _unitOfWorkTokenAccessor = unitOfWorkTokenAccessor;
    }

    public Task<ITenantInfo?> GetTenantAsync(
        string tenantId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(tenantId))
        {
            return Task.FromResult<ITenantInfo?>(null);
        }

        return GetHostDirectoryAsync(tenantId, cancellationToken);
    }

    private async Task<ITenantInfo?> GetHostDirectoryAsync(
        string tenantId,
        CancellationToken callerToken)
    {
        var unitOfWorkToken = _unitOfWorkTokenAccessor?.CurrentExecutionToken ?? default;
        CancellationTokenSource? linkedSource = null;
        CancellationToken effectiveToken;

        if (!unitOfWorkToken.CanBeCanceled)
        {
            effectiveToken = callerToken;
        }
        else if (!callerToken.CanBeCanceled)
        {
            effectiveToken = unitOfWorkToken;
        }
        else if (callerToken == unitOfWorkToken)
        {
            effectiveToken = callerToken;
        }
        else
        {
            linkedSource = CancellationTokenSource.CreateLinkedTokenSource(callerToken, unitOfWorkToken);
            effectiveToken = linkedSource.Token;
        }

        try
        {
            return await GetFromHostDirectoryAsync(tenantId, effectiveToken);
        }
        finally
        {
            linkedSource?.Dispose();
        }
    }

    private Task<ITenantInfo?> GetFromHostDirectoryAsync(
        string tenantId,
        CancellationToken cancellationToken)
    {
        // Directory reads must not inherit the caller's tenant frame or unit of work.
        using (ExecutionContext.SuppressFlow())
        {
            return Task.Run<ITenantInfo?>(async () =>
            {
                using var scope = _serviceScopeFactory.CreateScope();
                var tenantRepository = scope.ServiceProvider.GetRequiredService<ITenantRepository>();

                Domain.Permission.Tenant? tenant = null;

                if (Guid.TryParse(tenantId, out var guid))
                {
                    tenant = await tenantRepository.FindByIdAsync(guid, cancellationToken);
                }

                if (tenant == null)
                {
                    tenant = await tenantRepository.FindByNameAsync(tenantId.Trim(), cancellationToken);
                }

                if (tenant == null)
                {
                    _logger.LogWarning("Tenant not found in repository: {TenantId}", tenantId);
                    return null;
                }

                if (!tenant.IsActive || tenant.LifecycleState != Domain.Permission.TenantLifecycleState.Active)
                {
                    _logger.LogWarning("Tenant is inactive and will not be resolved: {TenantId}", tenantId);
                    return null;
                }

                return new TenantInfo(
                    tenant.Id.ToString(),
                    tenant.Name,
                    tenant.GetDefaultConnectionString());
            }, cancellationToken);
        }
    }
}
