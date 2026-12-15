using CrestCreates.Data.Abstractions;
using CrestCreates.Data.PalORM.Extensions;
using CrestCreates.Domain.Shared.Attributes;
using CrestCreates.Modularity;
using EnterpriseManagement.Application.Contracts.Interfaces;
using EnterpriseManagement.Persistence.PalORM;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using PalORM;
using PalORM.PostgreSql;

namespace EnterpriseManagement.Web.Modules;

/// <summary>
/// P1.6：新模块（MES）PalORM 组合——Provider 绑定（与 EF 默认并存、不共享事务）、
/// 有界仓储注册、版本化脚本应用与映射校验、示例种子。
/// </summary>
[CrestModule(typeof(WebModule), Order = 10)]
public sealed class PalOrmBusinessModule : ModuleBase
{
    public override void OnConfigureServices(IServiceCollection services)
    {
        services.AddPalOrmUnitOfWork<PostgreSqlProvider>(serviceProvider => new DbOptions
        {
            ConnectionString = PalOrmBusinessSettings.ResolveConnectionString(
                serviceProvider.GetRequiredService<IConfiguration>()),
            ConnectionTimeout = TimeSpan.FromSeconds(5),
            CommandTimeout = TimeSpan.FromSeconds(30),
            MaxRetries = 0,
            CircuitBreakerThreshold = 0
        });
        services.AddScoped<IMesProductionOrderRepository, MesProductionOrderStore>();
        services.AddScoped<IMesWorkOrderRepository, MesWorkOrderStore>();
        services.AddScoped<IMesOperationReportRepository, MesOperationReportStore>();
        services.AddScoped<ICrmRepository, CrmStore>();
        services.AddScoped<IOaRepository, OaStore>();
        services.AddScoped<MesDemoDataSeeder>();
        services.AddScoped<CrmDemoDataSeeder>();
        services.AddScoped<OaDemoDataSeeder>();
    }

    public override async Task OnApplicationInitializationAsync(IHost host)
    {
        var configuration = host.Services.GetRequiredService<IConfiguration>();
        if (!configuration.GetValue<bool>("Business:Enabled"))
            return;

        var connectionString = PalOrmBusinessSettings.ResolveConnectionString(configuration);
        if (configuration.GetValue<bool>("Business:ApplySchema"))
        {
            var environment = host.Services.GetRequiredService<IHostEnvironment>();
            var scriptPaths = PalOrmBusinessSettings.ResolveSchemaScriptPaths(environment.ContentRootPath, configuration);
            foreach (var scriptPath in scriptPaths)
            {
                await PalOrmBusinessSchema.ApplyAsync(
                    connectionString,
                    PalOrmBusinessSettings.ResolveSchema(configuration),
                    await File.ReadAllTextAsync(scriptPath));
            }
        }

        await PalOrmBusinessSchema.ValidateAsync(connectionString);

        await using var scope = host.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<MesDemoDataSeeder>().SeedAsync();
        await scope.ServiceProvider.GetRequiredService<CrmDemoDataSeeder>().SeedAsync();
        await scope.ServiceProvider.GetRequiredService<OaDemoDataSeeder>().SeedAsync();
    }
}
