using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Domain.Permission;
using CrestCreates.Domain.Repositories.Permission;
using CrestCreates.Domain.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace SaaSHelpdesk.EntityFrameworkCore;

/// <summary>
/// Reconciles the directory provisioning markers for every initialized tenant at startup. The
/// work only touches the host permission directory, so per-tenant failures are isolated and
/// reported instead of aborting host startup.
/// </summary>
public sealed class HelpdeskDirectoryPermissionBackfill
{
    private readonly HelpdeskPermissionDirectory _directory;
    private readonly IPermissionGrantRepository _grantRepository;
    private readonly ILogger<HelpdeskDirectoryPermissionBackfill> _logger;

    public HelpdeskDirectoryPermissionBackfill(
        HelpdeskPermissionDirectory directory,
        IPermissionGrantRepository grantRepository,
        ILogger<HelpdeskDirectoryPermissionBackfill> logger)
    {
        _directory = directory;
        _grantRepository = grantRepository;
        _logger = logger;
    }

    public async Task<TenantPermissionBackfillResult> BackfillAsync(CancellationToken cancellationToken = default)
    {
        var tenants = await _directory.Context.Tenants
            .Where(tenant => tenant.LifecycleState == TenantLifecycleState.Active &&
                             tenant.IsActive &&
                             tenant.InitializationStatus == TenantInitializationStatus.Initialized)
            .OrderBy(tenant => tenant.Id)
            .ToListAsync(cancellationToken);
        var updated = 0;
        var failures = new List<TenantPermissionBackfillFailure>();

        foreach (var tenant in tenants)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (await HelpdeskPermissionDefaults.EnsurePortalGrantsAsync(
                        _directory.Context, _grantRepository, tenant.Id, cancellationToken))
                {
                    updated++;
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                failures.Add(new TenantPermissionBackfillFailure(tenant.Id, exception.GetType().Name));
                _logger.LogError(
                    "Permission backfill failed for initialized tenant {TenantId} with {ErrorType}; other tenants will continue.",
                    tenant.Id,
                    exception.GetType().Name);
            }
        }

        return new TenantPermissionBackfillResult(updated, failures);
    }
}

public sealed record TenantPermissionBackfillFailure(Guid TenantId, string ErrorType);

public sealed record TenantPermissionBackfillResult(
    int UpdatedTenantCount,
    IReadOnlyList<TenantPermissionBackfillFailure> Failures);
