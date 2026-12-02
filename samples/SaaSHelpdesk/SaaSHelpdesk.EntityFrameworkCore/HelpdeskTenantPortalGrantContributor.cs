using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Domain.Repositories.Permission;
using CrestCreates.MultiTenancy.Abstract;
using Microsoft.Extensions.DependencyInjection;

namespace SaaSHelpdesk.EntityFrameworkCore;

/// <summary>
/// Provisions the customer portal defaults for a newly created tenant into the host permission
/// directory. The tenant database is never used for authorization facts.
/// </summary>
public sealed class HelpdeskTenantPortalGrantContributor : ITenantDataSeedContributor
{
    private readonly IServiceProvider _serviceProvider;

    public HelpdeskTenantPortalGrantContributor(IServiceProvider serviceProvider)
    {
        _serviceProvider = serviceProvider;
    }

    public async Task<TenantSeedResult> SeedAsync(
        TenantInitializationContext context,
        CancellationToken cancellationToken = default)
    {
        using var scope = _serviceProvider.CreateScope();
        var directory = scope.ServiceProvider.GetRequiredService<HelpdeskPermissionDirectory>();
        await HelpdeskPermissionDefaults.EnsurePortalGrantsAsync(
            directory.Context,
            scope.ServiceProvider.GetRequiredService<IPermissionGrantRepository>(),
            context.TenantId,
            cancellationToken);
        return TenantSeedResult.Succeeded();
    }
}
