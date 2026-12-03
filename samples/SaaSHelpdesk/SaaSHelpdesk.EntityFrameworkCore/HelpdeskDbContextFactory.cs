using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace SaaSHelpdesk.EntityFrameworkCore;

public sealed class HelpdeskDbContextFactory : IDesignTimeDbContextFactory<HelpdeskDbContext>
{
    public HelpdeskDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<HelpdeskDbContext>()
            .UseNpgsql("Host=localhost;Database=helpdesk-design;Username=design;Password=design")
            .Options;
        return new HelpdeskDbContext(options);
    }
}
