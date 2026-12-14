using CrestCreates.Data.EFCore;
using CrestCreates.Domain.Shared.Attributes;
using CrestCreates.Modularity;
using CrestCreates.Runtime.Persistence.PostgreSql;
using EnterpriseManagement.EntityFrameworkCore.Modules;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace EnterpriseManagement.Web.Modules;

[CrestModule(typeof(EntityFrameworkCoreModule), Order = 0)]
public class WebModule : ModuleBase
{
    public override async Task OnApplicationInitializationAsync(IHost host)
    {
        var runtimeOptions = host.Services.GetRequiredService<PostgreSqlRuntimePersistenceOptions>();
        var runtimeMigrations = host.Services.GetRequiredService<PostgreSqlRuntimeMigrationRunner>();
        await runtimeMigrations.ApplyAsync(new PostgreSqlRuntimeMigrationOptions
        {
            ApplyMigrations = runtimeOptions.ApplyMigrations
        });

        var runner = host.Services.GetRequiredService<HostMigrationAndSeedRunner>();
        await runner.RunAsync(host.Services);
    }
}