using CrestCreates.Web;
using CrestCreates.Web.PlatformManagement;
using CrestCreates.DynamicApi;
using CrestCreates.Capability;
using CrestCreates.AspNetCore.Authentication.OpenIddict;
using CrestCreates.Schema;
using CrestCreates.Schema.Abstractions;
using CrestCreates.Generated.HttpProjection;
using CrestCreates.Infrastructure.Authorization;
using CrestCreates.Modularity;
using CrestCreates.Security.Modules;
using CrestCreates.Application.AuditLog;
using CrestCreates.Application.Features;
using CrestCreates.Application.Identity;
using CrestCreates.Application.Settings;
using SaaSHelpdesk.Application.Contracts.Interfaces;
using SaaSHelpdesk.Application.Services;
using FluentValidation;
using Microsoft.Extensions.Options;
using SaaSHelpdesk.Web;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddScoped<CrestCreates.MultiTenancy.Abstract.IDataSeeder,
    SaaSHelpdesk.EntityFrameworkCore.HelpdeskInstallationStateSeeder>();

builder.AddCrestWeb();

// Runs after the framework host identity seeder: rotates a provably public legacy bootstrap
// hash (no origin record) to the configured deployment password.
builder.Services.AddScoped<CrestCreates.MultiTenancy.Abstract.IDataSeeder,
    SaaSHelpdesk.Web.HelpdeskLegacyBootstrapPasswordSeeder>();

// #129 S4: every Helpdesk AppService is served by its formal ExplicitHost projection.
builder.Services.AddCapabilityRuntime();
builder.Services.AddSingleton<ISchemaValidator, SchemaValidator>();
builder.Services.AddCrestCapabilityEndpoints();
// Qualify the Helpdesk activation because the platform assembly also exposes a generated extension.
GeneratedAppServiceHttpActivation_SaaSHelpdesk_002EApplication.AddGeneratedAppServiceHttp(builder.Services);
// Helpdesk serves platform management, including users and audit log queries. Retention requires
// its own activation with a retention kernel and store.
builder.Services.AddCrestPlatformManagementHttp();

builder.Services.AddAuthentication(options => options.DefaultScheme = "Helpdesk")
    .AddPolicyScheme("Helpdesk", "Helpdesk authentication", options =>
        options.ForwardDefaultSelector = context =>
            context.Request.Path.StartsWithSegments("/api/customer-portal") &&
            context.Request.Headers.ContainsKey("X-Customer-Key")
                ? "CustomerApiKey"
                : OpenIddict.Validation.AspNetCore.OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme)
    .AddScheme<SaaSHelpdesk.Web.Auth.CustomerApiKeyOptions, SaaSHelpdesk.Web.Auth.CustomerApiKeyAuthenticationHandler>(
        "CustomerApiKey", options => { });

builder.Services.AddSettingDefinitionProvider<SaaSHelpdesk.Domain.Settings.HelpdeskSettingDefinitionProvider>();
builder.Services.AddScoped<SaaSHelpdesk.EntityFrameworkCore.HelpdeskTenantTargetBackfill>();
builder.Services.AddScoped<
    CrestCreates.Validation.Modules.IValidationService,
    CrestCreates.Validation.Modules.ValidationService>();
builder.Services.AddValidatorsFromAssemblyContaining<SaaSHelpdesk.Application.Validators.CreateTicketDtoValidator>();
new SecurityModule(builder.Configuration).OnConfigureServices(builder.Services);

builder.Host.RegisterModules();

builder.Services.AddOptions<HelpdeskHostOptions>()
    .Configure<IConfiguration>((options, configuration) => options.Read(configuration))
    .ValidateOnStart();
builder.Services.AddTransient<IValidateOptions<HelpdeskHostOptions>, HelpdeskHostOptionsValidator>();
builder.Services.AddSingleton<HelpdeskStartupValidationService>();

var app = builder.Build();

app.UseCrestWeb();

// #129 S3: the activated contribution contexts are host-authoritative for their projection roots.
// Put them before host infrastructure resolvers (for example the OpenAPI schema context) so the
// map-time JSON verification sees the owning source-generated context, never a reflection-backed
// or metadata-modified resolver.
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

app.MapCrestCapabilityEndpoints();
app.MapCrestWeb();

app.Services.GetRequiredService<HelpdeskStartupValidationService>().Validate();
await app.InitializeCrestApplicationAsync();
using (var scope = app.Services.CreateScope())
{
    var targetBackfill = await scope.ServiceProvider
        .GetRequiredService<SaaSHelpdesk.EntityFrameworkCore.HelpdeskTenantTargetBackfill>()
        .BackfillAsync();
    if (targetBackfill.Failures.Count > 0)
    {
        app.Logger.LogWarning(
            "Tenant database target backfill completed with {FailureCount} unavailable tenants; {UpdatedCount} targets were recorded.",
            targetBackfill.Failures.Count,
            targetBackfill.UpdatedTenantCount);
    }
}
using (var scope = app.Services.CreateScope())
{
    await scope.ServiceProvider.GetRequiredService<SaaSHelpdesk.EntityFrameworkCore.TenantDatabaseIsolationService>()
        .ValidateAsync();
}
using (var scope = app.Services.CreateScope())
{
    var backfill = await scope.ServiceProvider.GetRequiredService<SaaSHelpdesk.EntityFrameworkCore.HelpdeskDirectoryPermissionBackfill>()
        .BackfillAsync();
    if (backfill.Failures.Count > 0)
    {
        app.Logger.LogWarning(
            "Tenant permission backfill completed with {FailureCount} failed tenants; {UpdatedCount} tenants were updated.",
            backfill.Failures.Count,
            backfill.UpdatedTenantCount);
    }
}

app.Run();

public partial class Program;
