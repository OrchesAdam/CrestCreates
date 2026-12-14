using CrestCreates.MultiTenancy.Abstract;
using CrestCreates.MultiTenancy;
using CrestCreates.DbContextProvider.Abstract;
using CrestCreates.Domain.DataFilter;
using CrestCreates.Domain.Repositories;
using CrestCreates.Domain.Repositories.Permission;
using CrestCreates.Domain.Shared.Attributes;
using CrestCreates.Modularity;
using CrestCreates.OpenApi;
using CrestCreates.Data.Abstractions;
using CrestCreates.AspNetCore.Authentication.OpenIddict;
using CrestCreates.Data.EFCore;
using CrestCreates.Data.EFCore.DataSeed;
using CrestCreates.Data.EFCore.DbContexts;
using CrestCreates.Data.EFCore.Extensions;
using CrestCreates.Data.EFCore.MultiTenancy;
using CrestCreates.Data.EFCore.PostgreSql.Configuration;
using CrestCreates.Data.EFCore.Repositories;
using CrestCreates.Data.EFCore.Settings;
using CrestCreates.Data.EFCore.UnitOfWork;
using CrestCreates.Data.EFCore.ValueConverters;
using EnterpriseManagement.Application.Modules;
using EnterpriseManagement.Domain.Repositories;
using EnterpriseManagement.EntityFrameworkCore.Repositories;
using EnterpriseManagement.EntityFrameworkCore.TenantSchema;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace EnterpriseManagement.EntityFrameworkCore.Modules;

[CrestModule(typeof(ApplicationModule), Order = -50)]
public class EntityFrameworkCoreModule : ModuleBase
{
    public override void OnConfigureServices(IServiceCollection services)
    {
        services.AddDbContext<EnterpriseManagementDbContext>((serviceProvider, options) =>
        {
            var configuration = serviceProvider.GetRequiredService<IConfiguration>();
            var currentTenant = serviceProvider.GetService<ICurrentTenant>();
            var connectionString = currentTenant?.Tenant?.ConnectionString
                                   ?? configuration.GetConnectionString("Default");
            options.UseNpgsql(connectionString).AddInterceptors(new StockBalanceConflictInterceptor());
        });

        services.AddCrestCreatesEfCorePostgreSql();

        services.AddUnitOfWork(OrmProvider.EfCore);
        services.AddScoped<EnterpriseManagement.Application.Events.IErpOutboxAppender, ErpOutboxAppender>();
        services.AddScoped<EnterpriseManagement.Application.Events.IErpGoodsReceiptDelivery, ErpDeliveryStatusReader>();
        services.AddEfCoreUnitOfWork();
        services.AddScoped<DbContext>(sp => sp.GetRequiredService<EnterpriseManagementDbContext>());
        services.AddScoped<IEntityFrameworkCoreDbContext>(sp =>
            new EfCoreDbContextAdapter(sp.GetRequiredService<EnterpriseManagementDbContext>()));
        services.AddScoped<IDataBaseContext>(sp =>
            sp.GetRequiredService<IEntityFrameworkCoreDbContext>());
        services.AddCrestEfCoreRepositories();

        // Authorization and identity truth live in the host directory; grant, tenant and identity
        // reads and writes must never route through the request tenant's business database.
        services.AddScoped<ErpHostDirectory>(serviceProvider =>
        {
            var configuration = serviceProvider.GetRequiredService<IConfiguration>();
            var connectionString = configuration.GetConnectionString("Default")
                ?? throw new InvalidOperationException(
                    "ConnectionStrings:Default is required for the ERP host directory.");
            return new ErpHostDirectory(new EnterpriseManagementDbContext(
                new DbContextOptionsBuilder<EnterpriseManagementDbContext>().UseNpgsql(connectionString).Options));
        });
        services.Replace(ServiceDescriptor.Scoped<IPermissionGrantRepository>(serviceProvider =>
            new PermissionGrantRepository(
                DirectoryDatabaseContext(serviceProvider),
                serviceProvider.GetRequiredService<ICurrentTenant>(),
                serviceProvider.GetRequiredService<DataFilterState>())));
        services.Replace(ServiceDescriptor.Scoped<IResourceAclRepository>(serviceProvider =>
            new ResourceAclRepository(
                DirectoryDatabaseContext(serviceProvider),
                serviceProvider.GetRequiredService<ICurrentTenant>(),
                serviceProvider.GetRequiredService<DataFilterState>())));
        services.Replace(ServiceDescriptor.Scoped<IUserRepository>(serviceProvider =>
            new UserRepository(
                DirectoryDatabaseContext(serviceProvider),
                serviceProvider.GetRequiredService<ICurrentTenant>(),
                serviceProvider.GetRequiredService<DataFilterState>())));
        services.Replace(ServiceDescriptor.Scoped<IRoleRepository>(serviceProvider =>
            new RoleRepository(
                DirectoryDatabaseContext(serviceProvider),
                serviceProvider.GetRequiredService<ICurrentTenant>(),
                serviceProvider.GetRequiredService<DataFilterState>())));
        services.Replace(ServiceDescriptor.Scoped<IUserRoleRepository>(serviceProvider =>
            new UserRoleRepository(
                DirectoryDatabaseContext(serviceProvider),
                serviceProvider.GetRequiredService<ICurrentTenant>(),
                serviceProvider.GetRequiredService<DataFilterState>())));
        services.Replace(ServiceDescriptor.Scoped<IRefreshTokenRepository>(serviceProvider =>
            new RefreshTokenRepository(
                DirectoryDatabaseContext(serviceProvider),
                serviceProvider.GetRequiredService<ICurrentTenant>(),
                serviceProvider.GetRequiredService<DataFilterState>())));
        services.Replace(ServiceDescriptor.Scoped<IIdentitySecurityLogRepository>(serviceProvider =>
            new IdentitySecurityLogRepository(
                DirectoryDatabaseContext(serviceProvider),
                serviceProvider.GetRequiredService<ICurrentTenant>(),
                serviceProvider.GetRequiredService<DataFilterState>())));
        services.Replace(ServiceDescriptor.Scoped<ITenantRepository>(serviceProvider =>
            new TenantRepository(
                DirectoryDatabaseContext(serviceProvider),
                serviceProvider.GetRequiredService<ICurrentTenant>(),
                serviceProvider.GetRequiredService<DataFilterState>())));

        // Audit logs stay with the tenant's business database; they are not authorization truth.
        services.Replace(ServiceDescriptor.Scoped<IAuditLogRepository>(serviceProvider =>
            new AuditLogRepository(
                serviceProvider.GetRequiredService<IDataBaseContext>(),
                serviceProvider.GetRequiredService<ICurrentTenant>())));

        // Tenant-provisioning migration context: tenants that target the host database itself
        // (shared target) use the host schema as-is; isolated targets get the business-only schema.
        services.RemoveAll<Func<string, DbContext>>();
        services.AddSingleton<Func<string, DbContext>>(serviceProvider =>
        {
            var configuration = serviceProvider.GetRequiredService<IConfiguration>();
            var hostConnectionString = configuration.GetConnectionString("Default")
                ?? throw new InvalidOperationException(
                    "ConnectionStrings:Default is required to resolve the ERP host database target.");
            var hostTarget = ResolveDatabaseTarget(hostConnectionString);
            return connectionString =>
            {
                if (string.Equals(ResolveDatabaseTarget(connectionString), hostTarget, StringComparison.Ordinal))
                {
                    var hostOptions = new DbContextOptionsBuilder<EnterpriseManagementDbContext>()
                        .UseNpgsql(connectionString)
                        .Options;
                    return new EnterpriseManagementDbContext(hostOptions);
                }

                var tenantOptions = new DbContextOptionsBuilder<ErpTenantDbContext>()
                    .UseNpgsql(connectionString)
                    .Options;
                return new ErpTenantDbContext(tenantOptions);
            };
        });
        services.TryAddScoped<ITenantSchemaMigrator, EfCoreTenantSchemaMigrator>();
        services.AddScoped<ITenantInitializationStore, EfCoreTenantInitializationStore>();

        services.AddSingleton<IOpenApiJsonTypeInfoContributor, JsonTypeInfoContributor<DictionaryJsonContext>>();

        services.AddScoped<IBomRepository, BomRepository>();

        // Procurement + inventory header repositories (Include(Lines)). Registered as their own
        // concrete type and contract; the generic ICrestRepositoryBase<T> binding above still
        // resolves the base for leaf entities (StockBalance/StockTransaction/Inbox).
        services.AddScoped<PurchaseRequisitionRepository>();
        services.AddScoped<EnterpriseManagement.Application.Contracts.Interfaces.IPurchaseRequisitionRepository>(sp => sp.GetRequiredService<PurchaseRequisitionRepository>());
        services.AddScoped<PurchaseOrderRepository>();
        services.AddScoped<EnterpriseManagement.Application.Contracts.Interfaces.IPurchaseOrderRepository>(sp => sp.GetRequiredService<PurchaseOrderRepository>());
        services.AddScoped<GoodsReceiptRepository>();
        services.AddScoped<EnterpriseManagement.Application.Contracts.Interfaces.IGoodsReceiptRepository>(sp => sp.GetRequiredService<GoodsReceiptRepository>());
        services.AddScoped<StockTransferRepository>();
        services.AddScoped<EnterpriseManagement.Application.Contracts.Interfaces.IStockTransferRepository>(sp => sp.GetRequiredService<StockTransferRepository>());
        services.AddScoped<StockCountRepository>();
        services.AddScoped<EnterpriseManagement.Application.Contracts.Interfaces.IStockCountRepository>(sp => sp.GetRequiredService<StockCountRepository>());
        services.AddScoped<EnterpriseManagement.Domain.Inventory.StockPostingManager>();

        services.AddScoped<EnterpriseManagement.Application.Contracts.Interfaces.ISalesOrderRepository, SalesOrderRepository>();

        services.AddScoped<EnterpriseManagement.Application.Contracts.Interfaces.ISalesShipmentRepository, SalesShipmentRepository>();

        services.AddScoped<EnterpriseManagement.Application.Contracts.Interfaces.IWorkOrderRepository, WorkOrderRepository>();

        services.AddScoped<EnterpriseManagement.Application.Contracts.Interfaces.IArApLedgerRepository, ArApLedgerRepository>();

        services.AddSettingManagementEfCore();

        services.AddSingleton<IEnumerable<Type>>(_ => new List<Type>
        {
            typeof(EnterpriseManagementDbContext),
            typeof(OpenIddictDbContext)
        });
        services.AddSingleton<HostMigrationAndSeedRunner>();

        // HostIdentityDataSeeder is registered by AddCrestWeb and runs first;
        // the ERP demo seeder depends on the host tenant it creates.
        services.AddScoped<IDataSeeder, ErpDataSeeder>();
    }

    private static IDataBaseContext DirectoryDatabaseContext(IServiceProvider serviceProvider) =>
        serviceProvider.GetRequiredService<ErpHostDirectory>().DatabaseContext;

    private static string ResolveDatabaseTarget(string connectionString)
    {
        var builder = new NpgsqlConnectionStringBuilder(connectionString);
        if (string.IsNullOrWhiteSpace(builder.Host) || string.IsNullOrWhiteSpace(builder.Database))
        {
            throw new InvalidOperationException(
                "ERP tenant database connections must specify a PostgreSQL host and database.");
        }

        return $"{builder.Host.Trim().ToLowerInvariant()}|{builder.Port}|{builder.Database.Trim()}";
    }
}