using System;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Data.EFCore.Repositories;
using CrestCreates.DbContextProvider.Abstract;
using CrestCreates.Domain.DataFilter;
using CrestCreates.Domain.Permission;
using CrestCreates.Domain.Repositories.Permission;
using CrestCreates.MultiTenancy.Abstract;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace SaaSHelpdesk.EntityFrameworkCore.Repositories;

public sealed class HelpdeskTenantRepository(
    IDataBaseContext dbContext,
    ICurrentTenant currentTenant,
    DataFilterState dataFilterState,
    IConfiguration configuration)
    : TenantRepository(dbContext, currentTenant, dataFilterState)
{
    public override async Task<Tenant> InsertAsync(Tenant entity, CancellationToken cancellationToken = default)
    {
        await SetDatabaseTargetAsync(entity, cancellationToken);
        return await base.InsertAsync(entity, cancellationToken);
    }

    public override async Task<Tenant> UpdateAsync(Tenant entity, CancellationToken cancellationToken = default)
    {
        await SetDatabaseTargetAsync(entity, cancellationToken);
        return await base.UpdateAsync(entity, cancellationToken);
    }

    private async Task SetDatabaseTargetAsync(Tenant tenant, CancellationToken cancellationToken)
    {
        var context = (DbContext)_dbContext.GetNativeContext();
        var entry = context.Entry(tenant);
        var hostTenantName = configuration["SeedIdentity:TenantId"] ?? "host";
        var connectionString = tenant.GetDefaultConnectionString();
        var previous = entry.Property("DatabaseTargetKey").OriginalValue as string;
        string? target;
        if (string.Equals(tenant.Name, hostTenantName, StringComparison.OrdinalIgnoreCase))
        {
            target = null;
        }
        else if (tenant.IsActive && tenant.LifecycleState == TenantLifecycleState.Active)
        {
            if (string.IsNullOrWhiteSpace(connectionString))
            {
                throw new InvalidOperationException($"Tenant '{tenant.Name}' requires an isolated database connection.");
            }

            target = await DatabaseTargetKey.ResolveManagedAsync(connectionString, cancellationToken);
            var hostConnection = configuration.GetConnectionString("Default");
            if (!string.IsNullOrWhiteSpace(hostConnection) &&
                string.Equals(target, await DatabaseTargetKey.ResolveManagedAsync(hostConnection, cancellationToken), StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"Tenant '{tenant.Name}' cannot use the host database target.");
            }
        }
        else
        {
            target = string.IsNullOrWhiteSpace(connectionString)
                ? previous
                : await DatabaseTargetKey.ResolveManagedAsync(connectionString, cancellationToken);
        }

        entry.Property("DatabaseTargetKey").CurrentValue = target;
    }
}
