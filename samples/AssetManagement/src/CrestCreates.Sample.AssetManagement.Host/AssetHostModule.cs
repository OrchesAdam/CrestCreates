using System.Text.Json;
using CrestCreates.Accountability.Abstractions.Sinks;
using CrestCreates.Accountability.Bootstrap;
using CrestCreates.Accountability.InMemory;
using CrestCreates.Agent.Abstractions;
using CrestCreates.Agent.Tools;
using CrestCreates.Authorization;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.AuditLogging.Abstractions.MethodAccountability;
using CrestCreates.AuditLogging.Interceptors;
using CrestCreates.AuditLogging.Middlewares;
using CrestCreates.Capability;
using CrestCreates.Capability.Abstractions;
using CrestCreates.Capability.Middleware;
using CrestCreates.Core.Abstractions.Identity;
using CrestCreates.Data.Abstractions;
using CrestCreates.Data.PalORM.Extensions;
using CrestCreates.Data.PalORM.UnitOfWork;
using CrestCreates.DistributedTransaction.Composition;
using CrestCreates.Domain.DataFilter;
using CrestCreates.Domain.DomainEvents;
using CrestCreates.Domain.Repositories;
using CrestCreates.Domain.Shared.Permissions;
using CrestCreates.DynamicApi;
using CrestCreates.EventBus.Abstractions;
using CrestCreates.EventBus.Local;
using CrestCreates.Form;
using CrestCreates.Form.Abstractions;
using CrestCreates.Generated.HttpProjection;
using CrestCreates.HumanTask;
using CrestCreates.HumanTask.Abstractions;
using CrestCreates.Infrastructure.Permission;
using CrestCreates.Mcp;
using CrestCreates.Metadata;
using CrestCreates.Metadata.Abstractions;
using CrestCreates.Metadata.Abstractions.DescriptorCapability;
using CrestCreates.Metadata.Abstractions.Runtime;
using CrestCreates.Metadata.Bootstrap;
using CrestCreates.Metadata.DescriptorCapability;
using CrestCreates.Metadata.Registry;
using CrestCreates.Modularity;
using CrestCreates.MultiTenancy;
using CrestCreates.MultiTenancy.Abstract;
using CrestCreates.OpenApi;
using CrestCreates.Runtime.Delivery;
using CrestCreates.Runtime.Persistence;
using CrestCreates.Runtime.Persistence.Abstractions.State;
using CrestCreates.Runtime.Persistence.PostgreSql;
using CrestCreates.Sample.AssetManagement.Application;
using CrestCreates.Sample.AssetManagement.Application.Authorization;
using CrestCreates.Sample.AssetManagement.Application.Handlers;
using CrestCreates.Sample.AssetManagement.Catalog.Domain;
using CrestCreates.Sample.AssetManagement.Catalog.Domain.PalOrm.Repositories;
using CrestCreates.Sample.AssetManagement.Contracts;
using CrestCreates.Sample.AssetManagement.Contracts.Json;
using CrestCreates.Sample.AssetManagement.Host.ApprovedReleases;
using CrestCreates.Sample.AssetManagement.Host.Json;
using CrestCreates.Sample.AssetManagement.Host.Projections;
using CrestCreates.Sample.AssetManagement.Host.ProductionRelease;
using CrestCreates.Sample.AssetManagement.Persistence;
using CrestCreates.Sample.AssetManagement.Persistence.PalOrm;
using CrestCreates.Schema;
using CrestCreates.Schema.Abstractions;
using CrestCreates.Workflow;
using CrestCreates.Workflow.Abstractions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Npgsql;
using PalORM;
using PalORM.PostgreSql;
using FeatureActivation = CrestCreates.Generated.CrestCreates_Sample_AssetManagement_Catalog_Feature.GeneratedCrudActivation;

namespace CrestCreates.Sample.AssetManagement.Host;

/// <summary>
/// Framework contributor contract for the AssetManagement golden host: every service registration and
/// post-build initialization lives here, so the entry point keeps only arguments, activation and the
/// HTTP pipeline. The host owns its catalog, identity, persistence and golden-scenario choices; the
/// framework composition helpers own the generic registration semantics.
/// </summary>
internal sealed class AssetHostModule : ModuleBase
{
    private readonly ConfigurationManager _configuration;
    private readonly bool _goldenScenario;
    private readonly bool _candidateGoldenScenario;
    private readonly bool _evolutionScenario;
    private readonly bool _palormScenario;
    private readonly SqliteAssetStore _assetStore;

    public AssetHostModule(
        ConfigurationManager configuration,
        bool goldenScenario,
        bool candidateGoldenScenario,
        bool evolutionScenario,
        bool palormScenario = false)
    {
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _goldenScenario = goldenScenario;
        _candidateGoldenScenario = candidateGoldenScenario;
        _evolutionScenario = evolutionScenario || configuration.GetValue<bool>(AssetProductionEvolutionOperator.EnabledSetting);
        _palormScenario = palormScenario;

        var databasePath = configuration["AssetManagement:DatabasePath"]
            ?? Path.Combine(Path.GetTempPath(), $"crestcreates-assets-{Environment.ProcessId}-{Guid.NewGuid():N}.db");
        configuration["AssetManagement:DatabasePath"] = databasePath;
        _assetStore = new SqliteAssetStore($"Data Source={databasePath}");
    }

    public override void OnConfigureServices(IServiceCollection services)
    {
        var runtimeConnectionString = _configuration["AssetManagement:RuntimeConnectionString"]
            ?? Environment.GetEnvironmentVariable("ASSET_MANAGEMENT_RUNTIME_CONNECTION_STRING");
        if (string.IsNullOrWhiteSpace(runtimeConnectionString))
            throw new InvalidOperationException("AssetManagement:RuntimeConnectionString is required; the golden application has no in-memory Runtime fallback.");
        var runtimeSchema = _configuration["AssetManagement:RuntimeSchema"]
            ?? Environment.GetEnvironmentVariable("ASSET_MANAGEMENT_RUNTIME_SCHEMA")
            ?? "crest_asset_runtime";

        var baseline = AssetApprovedRelease.GetBaseline();
        IDescriptor[] productionBaseline =
        [
            ..baseline,
            AssetDescriptorCatalog.MaintenanceInitialHumanTask,
            ProductionRelease.AssetProductionDescriptors.TrialTask,
            ProductionRelease.AssetProductionDescriptors.QualityTask,
            ProductionRelease.AssetProductionDescriptors.ReleaseInputSchema,
            ProductionRelease.AssetProductionDescriptors.ReleaseOutputSchema,
            ProductionRelease.AssetProductionDescriptors.ReleaseCapability
        ];
        var receipt = _configuration[AssetApprovedRelease.ReceiptSetting];
        if (receipt is not null && _candidateGoldenScenario)
            throw new InvalidOperationException("An Asset approved release cannot be used with the candidate golden scenario.");
        var release = receipt is null ? null : AssetApprovedRelease.Load(
            receipt, _configuration[AssetApprovedRelease.SigningKeySetting], baseline);
        var productionReceipt = _configuration[ProductionRelease.AssetProductionRelease.ReceiptSetting];
        if (productionReceipt is not null && _candidateGoldenScenario)
            throw new InvalidOperationException("An Asset production release cannot be combined with the candidate golden scenario.");
        var productionRelease = productionReceipt is null ? null : ProductionRelease.AssetProductionRelease.Load(
            productionReceipt, _configuration[ProductionRelease.AssetProductionRelease.SigningKeySetting], productionBaseline);
        IDescriptor[] inventory = productionRelease is not null
            ? release is not null
                ? [..productionBaseline, productionRelease.Workflow, release.Workflow]
                : [..productionBaseline, productionRelease.Workflow]
            : release is not null
                ? [..baseline, release.InitialTask, release.Workflow]
                : _candidateGoldenScenario
                    ? [..baseline, AssetDescriptorCatalog.MaintenanceInitialHumanTask, AssetCandidateDescriptorCatalog.MaintenanceWorkflow]
                    : baseline;

        var schemaRegistry = new SchemaRegistry(new RegistryValidationEngine<SchemaDescriptor>([]));
        schemaRegistry.Build([new AssetDescriptorProvider<SchemaDescriptor>(inventory.OfType<SchemaDescriptor>().ToArray())]);
        var capabilityRegistry = new CapabilityRegistry(new RegistryValidationEngine<CapabilityDescriptor>([]));
        var humanTaskRegistry = new HumanTaskRegistry(new RegistryValidationEngine<HumanTaskDescriptor>([]));
        humanTaskRegistry.Build([new AssetDescriptorProvider<HumanTaskDescriptor>(inventory.OfType<HumanTaskDescriptor>().ToArray())]);
        var workflowRegistry = new WorkflowRegistry(new RegistryValidationEngine<WorkflowDescriptor>([]));
        workflowRegistry.Build([new AssetDescriptorProvider<WorkflowDescriptor>(inventory.OfType<WorkflowDescriptor>().ToArray())]);
        var formRegistry = new FormRegistry(new RegistryValidationEngine<FormDescriptor>([]));
        formRegistry.Build([new AssetDescriptorProvider<FormDescriptor>(inventory.OfType<FormDescriptor>().ToArray())]);

        // Host policy choices own the framework defaults through the framework contributor contract.
        services.AddCapabilityInputValidationPolicy<AssetInputValidationPolicy>();
        services.AddCapabilityRuntime();
        services.AddDescriptorStableHash();
        services.AddMultiTenancy();
        services.AddInMemoryTenantProvider();
        services.AddDataFilterServices();
        // Register before AddCrestAuthorization so its TryAdd defaults (role-repository backed
        // resolver, directory-backed frame resolver) never land descriptors this host cannot satisfy.
        services.AddScoped<IPermissionRoleResolver, AssetPermissionRoleResolver>();
        services.AddPermissionDefinitionProvider<AssetPermissionDefinitionProvider>();
        services.AddAssetExecutionFrameResolver();
        services.AddScoped<AssetExecutionFrameScope>();
        services.AddCrestAuthorization();
        services.AddAccountability(options => options.RequireAtLeastOneSink = true);
        services.AddRuntimePersistence();
        services.AddSingleton<IRuntimeStateContractContributor, AssetRuntimeStateContractContributor>();
        services.AddCrestCreatesPostgreSqlRuntimePersistence(new PostgreSqlRuntimePersistenceOptions
        {
            ConnectionString = runtimeConnectionString,
            Schema = runtimeSchema,
            ApplyMigrations = true
        });
        services.AddRuntimeDelivery(options =>
        {
            if (_goldenScenario)
                options.PollingInterval = TimeSpan.FromMilliseconds(100);
            // S5 崩溃负控：首进程暂停 outbox 派发（首个 tick 早于写入即无影响），
            // kill 后由不带该变量的重启进程完成重放。
            if (string.Equals(
                    Environment.GetEnvironmentVariable("ASSET_MANAGEMENT_P5_OUTBOX_PAUSED"), "1",
                    StringComparison.Ordinal))
            {
                options.PollingInterval = TimeSpan.FromMinutes(1);
            }
        });
        services.AddTransient<AccountabilityHttpTerminalObserverMiddleware>();
        services.AddTransient<AccountabilityHttpOperationScopeMiddleware>();
        services.AddSingleton<InMemoryAuditSink>();
        services.AddSingleton<IAuditSink>(sp => sp.GetRequiredService<InMemoryAuditSink>());
        services.AddScoped<IAuditedMethodAccountabilityRuntime, AuditedMethodAccountabilityRuntime>();
        services.AddSingleton<ICapabilityHandlerModule>(new AssetCapabilityModule());
        services.AddSingleton<CrestCreates.Metadata.Abstractions.DescriptorCapability.ICapabilityHandlerRegistry>(new AssetCapabilityHandlerRegistry());
        services.AddCapabilityDescriptorGovernance();
        services.AddSingleton<ICapabilityHandlerModule>(new ProductionRelease.AssetProductionCapabilityModule());
        services.AddAssetMes(_configuration);
        if (productionRelease is not null)
        {
            services.AddHostedService(sp => new AssetMesTrialEventWorker(
                sp.GetRequiredService<IHttpClientFactory>(), _configuration, sp.GetRequiredService<IServiceScopeFactory>(),
                sp.GetRequiredService<ILogger<AssetMesTrialEventWorker>>(), productionRelease.TenantId));
        }
        services.AddSingleton(new AssetProductionRunEvidence(productionRelease));
        services.AddSingleton<IAssetStore>(_assetStore);
        services.AddSingleton<CrestCreates.Domain.Repositories.Permission.IPermissionGrantRepository, AssetPermissionGrantRepository>();
        services.AddSingleton<CrestCreates.Domain.Repositories.Permission.IResourceAclRepository, AssetResourceAclRepository>();
        services.AddScoped<AssetApplicationService>();
        services.AddScoped<AssetCompatibilityProjection>();
        services.AddCrestCapabilityEndpoints();
        services.AddCrestCompatibilityProjection();
        services.AddGeneratedAppServiceHttp();
        services.AddCrestOpenApi();
        if (_palormScenario)
        {
            // P5 D3/D4: palorm 模式激活——业务连接/租户绑定 + 生成的 PalORM 仓储闭包 +
            // 每程序集生成 CRUD 激活（贡献、handler module、JSON root、权限目录）。
            var palormConnectionString = _configuration["AssetManagement:PalOrmConnectionString"]
                ?? Environment.GetEnvironmentVariable("ASSET_MANAGEMENT_PALORM_CONNECTION_STRING")
                ?? runtimeConnectionString;
            var palormSchema = _configuration["AssetManagement:PalOrmSchema"]
                ?? Environment.GetEnvironmentVariable("ASSET_MANAGEMENT_PALORM_SCHEMA")
                ?? "crest_asset_business";
            var businessConnectionString = new NpgsqlConnectionStringBuilder(palormConnectionString)
            {
                SearchPath = palormSchema,
                ApplicationName = "crest-asset-business",
                Pooling = false
            }.ConnectionString;

            // P5 D4：Outbox 共享事务要求业务库与 Runtime 库是同一物理 PostgreSQL 数据库
            // （schema 可不同）；异库在启动期确定性拒绝。
            var runtimeIdentity = new NpgsqlConnectionStringBuilder(runtimeConnectionString);
            var businessIdentity = new NpgsqlConnectionStringBuilder(businessConnectionString);
            if (!string.Equals(runtimeIdentity.Host, businessIdentity.Host, StringComparison.OrdinalIgnoreCase)
                || runtimeIdentity.Port != businessIdentity.Port
                || !string.Equals(
                    runtimeIdentity.Database ?? runtimeIdentity.Username,
                    businessIdentity.Database ?? businessIdentity.Username,
                    StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    "PORM-I09/D4: the PalORM business database must be the same PostgreSQL database as the runtime " +
                    "persistence database; cross-database outbox composition is rejected at startup.");
            }

            services.Replace(ServiceDescriptor.Scoped<ICurrentTenant, AssetExecutionCurrentTenant>());
            services.AddUnitOfWork();
            services.AddPalOrmUnitOfWork<PostgreSqlProvider>(_ => new DbOptions
            {
                ConnectionString = businessConnectionString,
                ConnectionTimeout = TimeSpan.FromSeconds(5),
                CommandTimeout = TimeSpan.FromSeconds(30),
                MaxRetries = 0,
                CircuitBreakerThreshold = 0
            });
            services.TryAddScoped<IDomainEventPublisher, DomainEventPublisher>();
            services.AddScoped<ICrestRepositoryBase<AssetCatalogEntry, Guid>>(sp =>
                new AssetCatalogEntryRepository<PostgreSqlProvider>(
                    sp.GetRequiredService<PalOrmUnitOfWork<PostgreSqlProvider>>(),
                    sp.GetRequiredService<ICurrentTenant>(),
                    sp.GetRequiredService<ICurrentUser>(),
                    currentUserProvider: null,
                    sp.GetRequiredService<DataFilterState>()));
            services.AddScoped<AssetOutboxAppender>();
            // P5 D7 轨 2：领域写路径改用 PalORM store（包装器每次调用开/加入工作单元窗口）。
            services.RemoveAll<IAssetStore>();
            services.AddScoped<PalOrmAssetStore>();
            services.AddScoped<IAssetStore>(sp => new UnitOfWorkAssetStore(
                sp.GetRequiredService<IUnitOfWorkManager>(),
                sp.GetRequiredService<PalOrmAssetStore>()));
            services.AddScoped<AssetRecordChangeRecorder>();
            services.AddSingleton<AssetRecordChangeSeam>();
            services.AddSingleton(new AssetRecordChangeStoreOptions(businessConnectionString));
            services.AddSingleton<AssetRecordChangeEffectStore>();
            services.AddOutboxDeliveryHandler<AssetRecordChangedOutboxHandler>(AssetRecordChangedEvent.ContractId);
            FeatureActivation.AddGeneratedCrud(services);
        }
        services.AddSingleton<ISchemaRegistry>(schemaRegistry);
        services.AddSingleton<ICapabilityRegistry>(capabilityRegistry);
        services.AddSingleton<IHumanTaskRegistry>(humanTaskRegistry);
        services.AddSingleton<IWorkflowRegistry>(workflowRegistry);
        services.AddSingleton<IFormRegistry>(formRegistry);
        services.AddFormKernel();
        services.AddHumanTaskRuntime();
        services.AddSingleton<AssetMaintenanceTaskContractResolver>();
        services.AddHumanTaskCompletionObligation(AssetContractIds.MaintenanceHumanTask, 1, AssetContractIds.MaintenanceDecisionConsumer);
        services.AddHumanTaskCompletionObligation(AssetContractIds.MaintenanceInitialHumanTask, 1, AssetContractIds.MaintenanceDecisionConsumer);
        services.AddHumanTaskCompletionObligation(ProductionRelease.AssetProductionDescriptors.TrialTaskId, 1, AssetContractIds.MaintenanceDecisionConsumer);
        services.AddHumanTaskCompletionObligation(ProductionRelease.AssetProductionDescriptors.QualityTaskId, 1, AssetContractIds.MaintenanceDecisionConsumer);
        services.AddOutboxRequiredConsumer<HumanTaskCompletedEvent, AssetMaintenanceDecisionConsumer>(AssetContractIds.MaintenanceDecisionConsumer);
        services.AddWorkflowEngine();
        services.AddScoped<IAssetMaintenanceWorkflowVersionSelector>(sp =>
            new AssetMaintenanceWorkflowVersionSelector(sp.GetRequiredService<IAssetStore>(), release, productionRelease));
        services.AddScoped<IAssetMaintenanceWorkflowStarter, AssetMaintenanceWorkflowService>();
        services.AddScoped<AssetMaintenanceWorkflowService>();
        services.AddScoped<ILocalEventBus, AssetLocalEventBus>();
        services.AddSingleton<IDescriptorLookup>(new AssetDescriptorLookup(inventory));
        services.AddSingleton<ISchemaValidator, SchemaValidator>();
        services.AddHttpContextAccessor();
        services.AddAuthentication(AssetAuthenticationHandler.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, AssetAuthenticationHandler>(AssetAuthenticationHandler.SchemeName, _ => { });
        services.AddScoped<AssetExecutionIdentity>();
        services.AddScoped<ICurrentUser>(sp => sp.GetRequiredService<AssetExecutionIdentity>());
        services.AddScoped<ITenantContext>(sp => sp.GetRequiredService<AssetExecutionIdentity>());
        services.AddScoped<IAgentExecutionContextAccessor>(sp => sp.GetRequiredService<AssetExecutionIdentity>());
        services.AddCrestMcpToolProjection(options =>
        {
            options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
            options.SerializerOptions.TypeInfoResolver = AssetJsonContext.Default;
        });
        services.AddCrestAgentTools(options =>
        {
            options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
            options.SerializerOptions.TypeInfoResolver = AssetJsonContext.Default;
        });
        services.AddSingleton<AssetAgentToolApprovalGate>();
        services.AddSingleton<IAgentToolApprovalGate>(sp => sp.GetRequiredService<AssetAgentToolApprovalGate>());
        services.AddCrestHttpJsonResolver(new AssetCombinedJsonResolver());
        if (_evolutionScenario)
            services.AddAssetProductionEvolutionOperator();
    }

    public override async Task OnApplicationInitializationAsync(IHost host)
    {
        var services = host.Services;

        // P5 D6/PORM-I09：PalORM × CAP 不共享受管事务——CAP 在该宿主组合中在场即启动期拒绝。
        // 探测走 CAP 模块显式注册的组合标记（编译期类型；不依赖具体 hosted service 的 DI
        // 注册形状，也不使用 Type.GetType 反射查找——NativeAOT 下的权威准入机制）。
        if (_palormScenario)
        {
            var compositionMarker = services.GetService<DistributedTransactionCompositionMarker>();
            if (compositionMarker is not null
                && string.Equals(
                    compositionMarker.ProviderName,
                    DistributedTransactionCompositionMarker.CapProvider,
                    StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    "PORM-I09: the CAP distributed transaction provider supports EF Core managed transactions only; " +
                    "PalORM and CAP cannot be composed in the same host.");
            }
        }

        // #129 S2.3: compose the host capability registry from its static catalog plus exactly the
        // generated contributions this host activated; mapping verifies the frozen result.
        services.BuildFromHostCatalog([..AssetDescriptorCatalog.Capabilities, ProductionRelease.AssetProductionDescriptors.ReleaseCapability]);

        await SeedAssetPermissionsAsync(services);
        await _assetStore.InitializeAsync();
    }

    private static async Task SeedAssetPermissionsAsync(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<IPermissionGrantManager>();
        var userPermissions = new[] { AssetPermissions.Assets.Read, AssetPermissions.Assets.Search };
        var managerPermissions = userPermissions.Concat(new[]
        {
            AssetPermissions.Assets.Register,
            AssetPermissions.Assets.Update,
            AssetPermissions.Assets.Assign,
            AssetPermissions.Assets.Return,
            AssetPermissions.Assets.Transfer,
            AssetPermissions.Assets.RequestMaintenance,
            AssetPermissions.Assets.CompleteMaintenance
        });
        await GrantToRoleAsync(manager, AssetPermissionRoleResolver.AssetUserRole, userPermissions);
        await GrantToRoleAsync(manager, AssetPermissionRoleResolver.AssetManagerRole, managerPermissions);
        await GrantToRoleAsync(manager, AssetPermissionRoleResolver.QualityRole,
            userPermissions.Concat(new[] { AssetPermissions.Assets.CompleteMaintenance, AssetPermissions.Assets.ReleaseProduction }));
        await GrantToRoleAsync(manager, AssetPermissionRoleResolver.MesEvidenceRole, userPermissions);
    }

    private static async Task GrantToRoleAsync(
        IPermissionGrantManager manager,
        RoleId roleId,
        IEnumerable<string> permissions)
    {
        var subject = SubjectRef.ForRole(roleId);
        foreach (var permission in permissions)
        {
            await manager.GrantAsync(new PermissionGrantInfo
            {
                PermissionName = new PermissionName(permission),
                Subject = subject,
                Scope = PermissionGrantScope.Global
            });
        }
    }
}
