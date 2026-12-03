using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Domain.Permission;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace SaaSHelpdesk.EntityFrameworkCore;

public sealed record HelpdeskTenantTargetBackfillFailure(Guid TenantId, string ErrorType);

public sealed record HelpdeskTenantTargetBackfillResult(
    int UpdatedTenantCount,
    IReadOnlyList<HelpdeskTenantTargetBackfillFailure> Failures);

public sealed class HelpdeskTenantTargetBackfill
{
    private readonly HelpdeskDbContext _dbContext;
    private readonly IConfiguration _configuration;

    public HelpdeskTenantTargetBackfill(HelpdeskDbContext dbContext, IConfiguration configuration)
    {
        _dbContext = dbContext;
        _configuration = configuration;
    }

    public async Task<HelpdeskTenantTargetBackfillResult> BackfillAsync(CancellationToken cancellationToken = default)
    {
        var ownsTransaction = _dbContext.Database.CurrentTransaction is null;
        await using var transaction = ownsTransaction
            ? await _dbContext.Database.BeginTransactionAsync(cancellationToken)
            : null;
        await _dbContext.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtext({"Helpdesk.TenantDatabaseTargets.V1"}))", cancellationToken);
        var tenants = await _dbContext.Tenants
            .IgnoreQueryFilters()
            .Include(tenant => tenant.ConnectionStrings)
            .ToListAsync(cancellationToken);
        var claims = new Dictionary<string, Guid>(StringComparer.Ordinal);
        var failures = new List<HelpdeskTenantTargetBackfillFailure>();
        var updated = 0;
        var hostTenantName = _configuration["SeedIdentity:TenantId"] ?? "host";
        var hostConnectionString = _configuration.GetConnectionString("Default");
        if (!string.IsNullOrWhiteSpace(hostConnectionString))
        {
            claims[await DatabaseTargetKey.ResolveManagedAsync(hostConnectionString, cancellationToken)] = Guid.Empty;
        }

        foreach (var tenant in tenants)
        {
            var property = _dbContext.Entry(tenant).Property<string>("DatabaseTargetKey");
            var key = property.CurrentValue;
            if (string.Equals(tenant.Name, hostTenantName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var connectionString = tenant.ConnectionStrings
                .Where(connection => connection.Name == TenantConnectionString.DefaultName)
                .Select(connection => connection.Value)
                .SingleOrDefault();
            if (string.IsNullOrWhiteSpace(connectionString))
            {
                if (tenant.IsActive && tenant.LifecycleState == TenantLifecycleState.Active)
                {
                    throw new InvalidOperationException($"Tenant '{tenant.Name}' requires an isolated database connection.");
                }
                continue;
            }

            string resolved;
            try
            {
                resolved = await DatabaseTargetKey.ResolveManagedAsync(connectionString, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                failures.Add(new HelpdeskTenantTargetBackfillFailure(tenant.Id, exception.GetType().Name));
                continue;
            }

            if (!string.IsNullOrWhiteSpace(key) && !string.Equals(key, resolved, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"Tenant '{tenant.Name}' database target no longer matches its reservation.");
            }

            if (string.IsNullOrWhiteSpace(key))
            {
                property.CurrentValue = resolved;
                key = resolved;
                updated++;
            }

            if (claims.TryGetValue(key, out var ownerId))
            {
                var owner = ownerId == Guid.Empty ? "the host database" : $"tenant '{ownerId}'";
                throw new InvalidOperationException(
                    $"Tenant '{tenant.Id}' shares a database target with {owner}; isolated tenant databases are required.");
            }

            claims[key] = tenant.Id;
        }

        if (failures.Any(failure => tenants.Any(tenant =>
                tenant.Id == failure.TenantId &&
                tenant.IsActive && tenant.LifecycleState == TenantLifecycleState.Active)))
        {
            throw new InvalidOperationException("An active tenant database target could not be reserved.");
        }

        if (updated > 0)
        {
            await _dbContext.SaveChangesAsync(cancellationToken);
        }

        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }

        return new HelpdeskTenantTargetBackfillResult(updated, failures);
    }
}
