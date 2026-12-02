using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace SaaSHelpdesk.EntityFrameworkCore;

public sealed class TenantDatabaseIsolationService : BackgroundService
{
    private readonly ITenantDatabaseStore _tenantDatabaseStore;
    private readonly IConfiguration _configuration;

    public TenantDatabaseIsolationService(
        ITenantDatabaseStore tenantDatabaseStore,
        IConfiguration configuration)
    {
        _tenantDatabaseStore = tenantDatabaseStore;
        _configuration = configuration;
    }

    public async Task ValidateAsync(CancellationToken cancellationToken = default)
    {
        var hostTenantName = _configuration["SeedIdentity:TenantId"] ?? "host";
        var defaultConnectionString = _configuration.GetConnectionString("Default");
        var hostTarget = string.IsNullOrWhiteSpace(defaultConnectionString)
            ? null
            : await DatabaseTargetKey.ResolveManagedAsync(defaultConnectionString, cancellationToken);
        var tenants = await _tenantDatabaseStore.GetTargetsAsync(cancellationToken);
        var claimedTargets = new Dictionary<string, Guid>(StringComparer.Ordinal);
        if (hostTarget is not null)
        {
            claimedTargets[hostTarget] = Guid.Empty;
        }

        foreach (var tenant in tenants.OrderBy(tenant => tenant.TenantId))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.Equals(tenant.Name, hostTenantName, StringComparison.OrdinalIgnoreCase) ||
                string.IsNullOrWhiteSpace(tenant.Key))
            {
                continue;
            }

            if (claimedTargets.TryGetValue(tenant.Key, out var ownerId))
            {
                throw new InvalidOperationException(
                    $"Tenant '{tenant.TenantId}' shares a database target with tenant '{ownerId}'; isolated tenant databases are required.");
            }

            claimedTargets[tenant.Key] = tenant.TenantId;
        }

        foreach (var tenant in tenants.OrderBy(tenant => tenant.TenantId))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.Equals(tenant.Name, hostTenantName, StringComparison.OrdinalIgnoreCase) || !tenant.IsActive)
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(tenant.Key) || string.IsNullOrWhiteSpace(tenant.ConnectionString))
            {
                throw new InvalidOperationException(
                    $"Tenant '{tenant.TenantId}' does not have a reserved isolated database target.");
            }

            var actualTarget = await DatabaseTargetKey.ResolveManagedAsync(tenant.ConnectionString, cancellationToken);
            if (!string.Equals(tenant.Key, actualTarget, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"Tenant '{tenant.TenantId}' database target no longer matches its reservation.");
            }

            if (string.Equals(tenant.Key, hostTarget, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"Tenant '{tenant.TenantId}' cannot use the host database target.");
            }
        }
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.CompletedTask;

    public override async Task StartAsync(CancellationToken cancellationToken = default)
    {
        await ValidateAsync(cancellationToken);
        await base.StartAsync(cancellationToken);
    }
}
