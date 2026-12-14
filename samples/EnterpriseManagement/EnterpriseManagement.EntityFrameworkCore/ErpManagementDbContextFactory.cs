using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.Configuration;

namespace EnterpriseManagement.EntityFrameworkCore;

public class EnterpriseManagementDbContextFactory : IDesignTimeDbContextFactory<EnterpriseManagementDbContext>
{
    public EnterpriseManagementDbContext CreateDbContext(string[] args)
    {
        var configuration = new ConfigurationBuilder()
            .SetBasePath(Path.Combine(Directory.GetCurrentDirectory(), "../EnterpriseManagement.Web"))
            .AddJsonFile("appsettings.json")
            .AddEnvironmentVariables()
            .Build();

        var builder = new DbContextOptionsBuilder<EnterpriseManagementDbContext>();
        var connectionString = configuration.GetConnectionString("Default");
        builder.UseNpgsql(connectionString);

        return new EnterpriseManagementDbContext(builder.Options);
    }
}