using CrestCreates.Data.EFCore.DbContexts;
using CrestCreates.DbContextProvider.Abstract;

namespace EnterpriseManagement.EntityFrameworkCore;

/// <summary>
/// Scoped wrapper over the host-bound directory context. Users, roles, memberships,
/// refresh tokens, security logs, permission grants and tenants are read and written
/// here only; tenant isolation stays row-level through TenantId.
/// </summary>
public sealed class ErpHostDirectory : IDisposable
{
    private IDataBaseContext? _databaseContext;

    public ErpHostDirectory(EnterpriseManagementDbContext context)
    {
        Context = context;
    }

    public EnterpriseManagementDbContext Context { get; }

    public IDataBaseContext DatabaseContext => _databaseContext ??= new EfCoreDbContextAdapter(Context);

    public void Dispose() => Context.Dispose();
}
