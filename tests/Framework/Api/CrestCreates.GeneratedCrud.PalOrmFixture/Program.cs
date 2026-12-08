using CrestCreates.Accountability.Bootstrap;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.Capability;
using CrestCreates.Capability.Middleware;
using CrestCreates.Data.Abstractions;
using CrestCreates.Data.PalORM.Extensions;
using CrestCreates.Data.PalORM.UnitOfWork;
using CrestCreates.Domain.DataFilter;
using CrestCreates.Domain.DomainEvents;
using CrestCreates.Domain.Repositories;
using CrestCreates.Domain.Shared.DataFilter;
using CrestCreates.DynamicApi;
using CrestCreates.GeneratedCrud.PalOrmFixture;
using CrestCreates.GeneratedCrud.PalOrmFixture.Domain;
using CrestCreates.GeneratedCrud.PalOrmFixture.Domain.PalOrm.Repositories;
using CrestCreates.Metadata.Abstractions.Bootstrap;
using CrestCreates.Metadata.Abstractions.DescriptorBinding;
using CrestCreates.MultiTenancy.Abstract;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PalORM;
using PalORM.PostgreSql;
using FeatureActivation = CrestCreates.Generated.CrestCreates_GeneratedCrud_PalOrmFixture_Feature.GeneratedCrudActivation;
using SecondFeatureActivation = CrestCreates.Generated.CrestCreates_GeneratedCrud_PalOrmFixture_SecondFeature.GeneratedCrudActivation;

// #197 P4 S7 host: the real Web Host over the two generated PalORM Features, backed by PostgreSQL 16.
// Every CRUD wire contract member comes from the Features' toolchain output; this Program only
// composes the framework runtime, the fixture DI seams and the PalORM unit of work. Only the primary
// Feature is woven (Rougamo.Fody), so its generated [UnitOfWorkMo] methods — writes and PalORM reads —
// own their transactions; the second Feature is deliberately left unwoven and its gate scenarios
// supply explicit read scopes.

var builder = WebApplication.CreateBuilder(args);

// Gate mode: bind an ephemeral loopback port; PalOrmNativeGate drives the scenario matrix in-process
// and the exit code carries the verdict. One isolated schema per run, dropped on exit.
var gateMode = args.Contains("--palorm-gate");
if (gateMode)
{
    builder.WebHost.UseUrls("http://127.0.0.1:0");
}

// The dedicated PostgreSQL 16 instance (cc-197-pg) — shared with the S6 JIT contract suite.
var baseConnectionString = Environment.GetEnvironmentVariable("CREST_PALORM_TEST_PG_CONNECTION")
    ?? throw new InvalidOperationException(
        "CREST_PALORM_TEST_PG_CONNECTION must carry the PostgreSQL 16 connection string.");
var schema = gateMode ? PalOrmNativeGate.NewSchemaName() : null;
if (gateMode)
{
    PalOrmNativeGate.PrepareSchema(baseConnectionString, schema!);
}

var connectionString = gateMode
    ? $"{baseConnectionString};Search Path={schema};Application Name=crest-palorm-native-gate;Pooling=false"
    : baseConnectionString;

builder.Services.AddCapabilityRuntime();
builder.Services.AddAccountability();

builder.Services.RemoveAll<ValidationMiddleware>();
builder.Services.RemoveAll<IBootstrapValidator>();
builder.Services.RemoveAll<IDescriptorBindingStatusContributor>();

builder.Services.AddSingleton(new CapabilityPipelineBuilder());
builder.Services.AddCrestCompatibilityProjection();

// The generated per-assembly activations, called exactly as an ordinary consumer would. Both
// assemblies are activated once here; the S6 JIT suite owns the double-activation idempotence proof.
FeatureActivation.AddGeneratedCrud(builder.Services);
SecondFeatureActivation.AddGeneratedCrud(builder.Services);

// The DI seams the generated services inject: mutable tenant/current-user fixtures (the gate
// switches identity mid-matrix), the pass-through data-permission filter and the no-op event sink.
builder.Services.AddSingleton<PalOrmFixtureCurrentUser>();
builder.Services.AddSingleton<ICurrentUser>(serviceProvider => serviceProvider.GetRequiredService<PalOrmFixtureCurrentUser>());
builder.Services.AddSingleton<PalOrmFixtureCurrentTenant>();
builder.Services.AddSingleton<ICurrentTenant>(serviceProvider => serviceProvider.GetRequiredService<PalOrmFixtureCurrentTenant>());
builder.Services.AddSingleton<IPermissionChecker, PalOrmFixturePermissionChecker>();
builder.Services.AddSingleton<IDataPermissionFilter, PalOrmFixtureDataPermissionFilter>();
builder.Services.AddSingleton<IDomainEventPublisher, PalOrmFixtureDomainEventPublisher>();
builder.Services.AddSingleton(new DataFilterState());

// The unique UnitOfWork assembly entry plus the PalORM provider binding: the woven write methods
// resolve IUnitOfWorkManager through the scoped provider and own one transaction per call.
builder.Services.AddUnitOfWork();
builder.Services.AddPalOrmUnitOfWork<PostgreSqlProvider>(_ => new DbOptions
{
    ConnectionString = connectionString,
    ConnectionTimeout = TimeSpan.FromSeconds(5),
    CommandTimeout = TimeSpan.FromSeconds(5),
    MaxRetries = 0,
    CircuitBreakerThreshold = 0
});

// The generated PalORM repositories are host-closed over the PostgreSQL provider, exactly like the
// S6 contract suite wiring.
builder.Services.AddScoped<ICrestRepositoryBase<PalItem, Guid>>(serviceProvider => new PalItemRepository<PostgreSqlProvider>(
    serviceProvider.GetRequiredService<PalOrmUnitOfWork<PostgreSqlProvider>>(),
    serviceProvider.GetRequiredService<ICurrentTenant>(),
    serviceProvider.GetRequiredService<ICurrentUser>(),
    currentUserProvider: null,
    serviceProvider.GetRequiredService<DataFilterState>()));
builder.Services.AddScoped<ICrestRepositoryBase<PalTag, Guid>>(serviceProvider => new PalTagRepository<PostgreSqlProvider>(
    serviceProvider.GetRequiredService<PalOrmUnitOfWork<PostgreSqlProvider>>(),
    serviceProvider.GetRequiredService<ICurrentTenant>(),
    serviceProvider.GetRequiredService<ICurrentUser>(),
    currentUserProvider: null,
    serviceProvider.GetRequiredService<DataFilterState>()));

builder.Services.AddAuthorization();
builder.Services.AddAuthentication(PalOrmFixtureAuthenticationHandler.SchemeName)
    .AddScheme<AuthenticationSchemeOptions, PalOrmFixtureAuthenticationHandler>(
        PalOrmFixtureAuthenticationHandler.SchemeName, _ => { });

builder.Services.AddLogging();

var app = builder.Build();

app.UseAuthentication();
app.UseAuthorization();

// Map-time contract verification runs here: the generated contributions must answer their required
// JSON roots from the source-generated contexts (reflection is disabled by construction).
app.MapCrestCapabilityEndpoints();

if (gateMode)
{
    return PalOrmNativeGate.RunAsync(app, baseConnectionString, schema!).GetAwaiter().GetResult();
}

app.Run();
return 0;

public partial class Program;
