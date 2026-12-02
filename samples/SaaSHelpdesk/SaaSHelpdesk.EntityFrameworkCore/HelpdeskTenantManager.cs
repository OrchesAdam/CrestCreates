using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Domain.Permission;
using CrestCreates.Domain.Shared;
using CrestCreates.Domain.Repositories.Permission;
using CrestCreates.MultiTenancy;
using Microsoft.Extensions.Configuration;

namespace SaaSHelpdesk.EntityFrameworkCore;

public sealed class HelpdeskTenantManager(
    TenantManager inner,
    ITenantRepository tenantRepository,
    ITenantDatabaseStore databaseStore,
    IConfiguration configuration) : ITenantManager
{
    public async Task<Tenant> CreateAsync(
        string name,
        string? displayName,
        string? defaultConnectionString)
    {
        await ValidateTargetAsync(name, defaultConnectionString, null);
        return await inner.CreateAsync(name, displayName, defaultConnectionString);
    }

    public async Task<Tenant> UpdateAsync(
        string name,
        string? displayName,
        string? defaultConnectionString,
        CancellationToken cancellationToken = default)
    {
        var existing = await tenantRepository.FindByNameAsync(name.Trim(), cancellationToken)
            ?? throw new InvalidOperationException($"Tenant '{name}' not found.");
        await ValidateTargetAsync(name, defaultConnectionString, existing.Id, cancellationToken);
        return await inner.UpdateAsync(name, displayName, defaultConnectionString, cancellationToken);
    }

    public async Task SetActiveAsync(string name, bool isActive, CancellationToken cancellationToken = default)
    {
        if (isActive)
        {
            var tenant = await tenantRepository.FindByNameAsync(name.Trim(), cancellationToken)
                ?? throw new InvalidOperationException($"Tenant '{name}' not found.");
            await ValidateTargetAsync(name, tenant.GetDefaultConnectionString(), tenant.Id, cancellationToken);
            await databaseStore.ReserveAsync(tenant.Id, tenant.GetDefaultConnectionString()!, cancellationToken);
        }

        await inner.SetActiveAsync(name, isActive, cancellationToken);
    }

    public Task DeleteTenantOnlyAsync(Tenant tenant, CancellationToken cancellationToken = default) =>
        inner.DeleteTenantOnlyAsync(tenant, cancellationToken);

    private async Task ValidateTargetAsync(string name, string? connectionString, Guid? tenantId,
        CancellationToken cancellationToken = default)
    {
        var hostTenantName = configuration["SeedIdentity:TenantId"] ?? "host";
        if (string.Equals(name, hostTenantName, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException($"Tenant '{name}' requires an isolated database connection.");
        }

        var targetKey = await DatabaseTargetKey.ResolveManagedAsync(connectionString, cancellationToken);
        var hostConnection = configuration.GetConnectionString("Default");
        if (!string.IsNullOrWhiteSpace(hostConnection) &&
            string.Equals(targetKey, await DatabaseTargetKey.ResolveManagedAsync(hostConnection, cancellationToken), StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Tenant '{name}' cannot use the host database target.");
        }

        var targets = await databaseStore.GetTargetsAsync(cancellationToken);
        var conflict = targets.FirstOrDefault(target =>
            target.TenantId != tenantId && string.Equals(target.Key, targetKey, StringComparison.Ordinal));
        if (conflict is not null)
        {
            throw new InvalidOperationException(
                $"Tenant '{name}' shares a database target with tenant '{conflict.TenantId}'; isolated tenant databases are required.");
        }
    }
}
