using System;
using CrestCreates.Data.EFCore.DbContexts;
using CrestCreates.DbContextProvider.Abstract;

namespace SaaSHelpdesk.EntityFrameworkCore;

/// <summary>
/// The host directory is the only authorization and identity truth: tenants, users, roles,
/// memberships, refresh tokens, security logs, grants and provisioning provenance live in the
/// host database, independent of the request tenant. Repositories bound to this directory can
/// never observe or mutate a tenant-local copy; tenant isolation is row-level via TenantId.
/// </summary>
public sealed class HelpdeskHostDirectory : IDisposable
{
    private IDataBaseContext? _databaseContext;

    public HelpdeskHostDirectory(HelpdeskDbContext context)
    {
        Context = context;
    }

    public HelpdeskDbContext Context { get; }

    /// <summary>
    /// Framework repositories consume <see cref="IDataBaseContext"/>; the adapter keeps its
    /// lifetime owned by this directory and never routes into a tenant request context.
    /// </summary>
    public IDataBaseContext DatabaseContext =>
        _databaseContext ??= new EfCoreDbContextAdapter(Context);

    public void Dispose() => Context.Dispose();
}
