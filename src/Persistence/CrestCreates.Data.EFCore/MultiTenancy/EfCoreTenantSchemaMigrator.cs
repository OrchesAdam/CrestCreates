using System;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.MultiTenancy.Abstract;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CrestCreates.Data.EFCore.MultiTenancy;

public class EfCoreTenantSchemaMigrator : ITenantSchemaMigrator
{
    private readonly Func<string, DbContext> _tenantDbContextFactory;
    private readonly ILogger<EfCoreTenantSchemaMigrator> _logger;
    private readonly IEnumerable<ITenantMigrationTargetGuard> _targetGuards;

    public EfCoreTenantSchemaMigrator(
        Func<string, DbContext> tenantDbContextFactory,
        ILogger<EfCoreTenantSchemaMigrator> logger)
        : this(tenantDbContextFactory, logger, targetGuards: null)
    {
    }

    public EfCoreTenantSchemaMigrator(
        Func<string, DbContext> tenantDbContextFactory,
        ILogger<EfCoreTenantSchemaMigrator> logger,
        IEnumerable<ITenantMigrationTargetGuard>? targetGuards = null)
    {
        _tenantDbContextFactory = tenantDbContextFactory;
        _logger = logger;
        _targetGuards = targetGuards ?? Array.Empty<ITenantMigrationTargetGuard>();
    }

    public async Task<TenantMigrationResult> RunAsync(
        TenantInitializationContext context,
        CancellationToken cancellationToken = default)
    {
        var leases = new List<IAsyncDisposable>();
        DbContext? dbContext = null;
        Exception? failure = null;
        try
        {
            dbContext = _tenantDbContextFactory(context.ConnectionString!);
            foreach (var guard in _targetGuards)
            {
                var lease = await guard.AcquireAsync(dbContext, context.TenantId, cancellationToken);
                if (lease is not null)
                {
                    leases.Add(lease);
                }
            }

            if (dbContext is ILegacyDatabaseMigrationBaseline baseline)
            {
                await baseline.ApplyAsync(dbContext, cancellationToken);
            }

            await dbContext.Database.MigrateAsync(cancellationToken);
        }
        catch (Exception exception)
        {
            failure = exception;
        }
        finally
        {
            for (var index = leases.Count - 1; index >= 0; index--)
            {
                await DisposeResourceAsync(leases[index]);
            }

            if (dbContext is not null)
            {
                await DisposeResourceAsync(dbContext);
            }
        }

        if (failure is OperationCanceledException)
        {
            ExceptionDispatchInfo.Throw(failure);
        }

        if (failure is not null)
        {
            _logger.LogError(failure, "Migration failed for tenant {TenantId}", context.TenantId);
            return TenantMigrationResult.Failed(failure.Message);
        }

        return TenantMigrationResult.Succeeded();

        async ValueTask DisposeResourceAsync(IAsyncDisposable resource)
        {
            try
            {
                await resource.DisposeAsync();
            }
            catch (Exception exception)
            {
                // Keep the migration failure, or the first cleanup failure if migration completed.
                failure ??= exception;
            }
        }
    }
}
