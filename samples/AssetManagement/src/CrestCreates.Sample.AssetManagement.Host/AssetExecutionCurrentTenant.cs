using CrestCreates.MultiTenancy.Abstract;

namespace CrestCreates.Sample.AssetManagement.Host;

/// <summary>
/// P5 D4: in palorm mode the PalORM repository's enforced tenant predicate must read the execution
/// identity, not the process-global ambient tenant. This adapter maps the scoped
/// <see cref="ITenantContext"/> onto <see cref="ICurrentTenant"/> read-only; the framework tenant
/// switching surface stays unused in this host.
/// </summary>
internal sealed class AssetExecutionCurrentTenant(ITenantContext tenantContext) : ICurrentTenant
{
    public ITenantInfo? Tenant => Id is { } id ? new AssetExecutionTenantInfo(id) : null;

    public string? Id => tenantContext.CurrentTenantId;

    public Task<IDisposable> ChangeAsync(string tenantId)
        => throw new NotSupportedException("The Asset host resolves the tenant from the request identity; ambient tenant switching is not supported.");

    public IDisposable Change(ITenantInfo? tenant)
        => throw new NotSupportedException("The Asset host resolves the tenant from the request identity; ambient tenant switching is not supported.");

    public void SetTenantId(string tenantId)
        => throw new NotSupportedException("The Asset host resolves the tenant from the request identity; ambient tenant switching is not supported.");

    private sealed record AssetExecutionTenantInfo(string Id) : ITenantInfo
    {
        public string Name => Id;

        public string? ConnectionString => null;
    }
}
