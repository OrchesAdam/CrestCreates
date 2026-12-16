using CrestCreates.Scheduling.Quartz.Services;
using CrestCreates.Scheduling.Services;
using EnterpriseManagement.Application.Jobs;
using CrestCreates.Platform.Agent.Http;
using CrestCreates.Web;
using CrestCreates.Web.PlatformManagement;
using EnterpriseManagement.Web.Agent;
using EnterpriseManagement.Web.Approval;
using EnterpriseManagement.Web.Integration;
using CrestCreates.DynamicApi;
using CrestCreates.Capability;
using CrestCreates.Schema;
using CrestCreates.Schema.Abstractions;
using CrestCreates.Generated.HttpProjection;
using CrestCreates.Modularity;
using CrestCreates.Security.Modules;
using CrestCreates.Application.Features;
using CrestCreates.Application.Settings;
using CrestCreates.Data.EFCore.Features;
using EnterpriseManagement.Application.Validators;
using EnterpriseManagement.Domain.Features;
using EnterpriseManagement.Domain.Settings;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection.Extensions;

var builder = WebApplication.CreateBuilder(args);

builder.AddCrestWeb();
builder.Services.AddErpIntegration();
builder.Services.AddErpRabbitMqTransport(builder.Configuration);

builder.Services.AddErpApprovalRuntime(builder.Configuration);
builder.Services.AddErpCopilotAgent();
builder.Services.AddQuartzScheduling();
builder.Services.AddScoped<LowStockScanJob>();

builder.Services.AddFeatureManagement();
builder.Services.AddFeatureManagementEfCore();
builder.Services.AddFeatureDefinitionProvider<ErpFeatureDefinitionProvider>();
builder.Services.AddSettingDefinitionProvider<ErpSettingDefinitionProvider>();

// Every ERP AppService is served by its formal ExplicitHost projection.
builder.Services.AddCapabilityRuntime();
builder.Services.AddSingleton<ISchemaValidator, SchemaValidator>();
builder.Services.AddCrestCapabilityEndpoints();
builder.Services.AddCrestPlatformManagementHttp();
GeneratedAppServiceHttpActivation_EnterpriseManagement_002EApplication.AddGeneratedAppServiceHttp(builder.Services);

builder.Services.AddScoped<
    CrestCreates.Validation.Modules.IValidationService,
    CrestCreates.Validation.Modules.ValidationService>();
builder.Services.AddValidatorsFromAssemblyContaining<CreateMaterialDtoValidator>();
new SecurityModule(builder.Configuration).OnConfigureServices(builder.Services);

builder.Host.RegisterModules();
// P2.4：模块注册完成后再替换——PalORM 帧内的集成事件追加经 lease + borrower 与业务写入同事务提交。
builder.Host.ConfigureServices((_, services) => services.Replace(ServiceDescriptor.Scoped<
    EnterpriseManagement.Application.Events.IErpOutboxAppender,
    EnterpriseManagement.Web.Integration.ErpFrameAwareOutboxAppender>()));

var app = builder.Build();

app.UseCrestWeb();

// The activated contribution contexts are host-authoritative for their projection roots;
// put them before host infrastructure resolvers so map-time JSON verification sees the
// owning source-generated context.
var generatedProjectionContexts = app.Services
    .GetServices<CapabilityEndpointContribution>()
    .Select(contribution => contribution.JsonContext)
    .Where(context => context is not null)
    .ToArray();
if (generatedProjectionContexts.Length > 0)
{
    var httpJsonOptions = app.Services
        .GetRequiredService<Microsoft.Extensions.Options.IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>>()
        .Value.SerializerOptions;
    var resolverChain = httpJsonOptions.TypeInfoResolverChain;
    foreach (var context in generatedProjectionContexts.Reverse())
    {
        resolverChain.Remove(context!);
        resolverChain.Insert(0, context!);
    }
}

app.UseDefaultFiles();
app.UseStaticFiles();

app.MapCrestCapabilityEndpoints();
app.MapCrestPlatformAgentEvents();
app.MapCrestWeb();
app.MapErpIntegration();
app.MapHealthChecks("/health/ready");

await app.InitializeCrestApplicationAsync();

try
{
    var scheduler = app.Services.GetRequiredService<ISchedulerService>();
    if (app.Configuration.GetValue("Erp:LowStockScanEnabled", true))
    {
        await scheduler.RegisterAsync<LowStockScanJob>(new JobMetadata
        {
            Name = "erp-low-stock-scan",
            Group = "erp",
            CronExpression = "0 0/15 * * * ?",
            Timeout = TimeSpan.FromMinutes(1)
        });
    }
}
catch (Exception exception)
{
    app.Logger.LogWarning(exception, "ERP low-stock scan could not be scheduled.");
}

app.MapFallbackToFile("index.html");

app.Run();

public partial class Program;