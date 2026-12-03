using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace SaaSHelpdesk.EntityFrameworkCore.TenantSchema;

public sealed class HelpdeskTenantDbContextFactory : IDesignTimeDbContextFactory<HelpdeskTenantDbContext>
{
    public HelpdeskTenantDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<HelpdeskTenantDbContext>()
            .UseNpgsql("Host=localhost;Database=helpdesk-tenant-design;Username=design;Password=design")
            .Options;
        return new HelpdeskTenantDbContext(options);
    }
}
