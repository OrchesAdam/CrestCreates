using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace EnterpriseManagement.EntityFrameworkCore.TenantSchema;

public sealed class ErpTenantDbContextFactory : IDesignTimeDbContextFactory<ErpTenantDbContext>
{
    public ErpTenantDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<ErpTenantDbContext>()
            .UseNpgsql("Host=localhost;Database=erp-tenant-design;Username=design;Password=design")
            .Options;
        return new ErpTenantDbContext(options);
    }
}
