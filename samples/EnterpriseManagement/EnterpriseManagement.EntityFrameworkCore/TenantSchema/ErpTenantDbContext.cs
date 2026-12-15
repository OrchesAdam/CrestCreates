using System.Diagnostics.CodeAnalysis;
using CrestCreates.Data.EFCore.Extensions;
using Microsoft.EntityFrameworkCore;

namespace EnterpriseManagement.EntityFrameworkCore.TenantSchema;

/// <summary>
/// Tenant business database schema. Identity, authorization and tenant directory
/// tables exist only in the host directory; this context never models them.
/// </summary>
[UnconditionalSuppressMessage("Trimming", "IL2026:Members annotated with 'RequiresUnreferencedCodeAttribute' require dynamic access otherwise can break functionality when trimming application code", Justification = "EF Core DbContext is not fully trim-compatible")]
public class ErpTenantDbContext : DbContext
{
    public ErpTenantDbContext(DbContextOptions<ErpTenantDbContext> options) : base(options) { }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        ErpBusinessModelConfiguration.Configure(modelBuilder);

        modelBuilder.ConfigureConcurrencyStamp();
    }
}
