using System.Collections.Generic;
using System;
using CrestCreates.MultiTenancy.Abstract;
using CrestCreates.MultiTenancy;
using CrestCreates.DbContextProvider.Abstract;
using CrestCreates.Domain.Repositories;
using CrestCreates.Domain.Repositories.Permission;
using CrestCreates.Domain.Permission;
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
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using SaaSHelpdesk.Application.Modules;
using SaaSHelpdesk.Domain.Repositories;
using SaaSHelpdesk.EntityFrameworkCore.Repositories;

namespace SaaSHelpdesk.EntityFrameworkCore.Modules;

[CrestModule(typeof(ApplicationModule), Order = -50)]
public class EntityFrameworkCoreModule : ModuleBase
{
    public override void OnConfigureServices(IServiceCollection services)
    {
        // Register DbContext
        services.AddDbContext<HelpdeskDbContext>((serviceProvider, options) =>
        {
            var configuration = serviceProvider.GetRequiredService<IConfiguration>();
            var defaultConnectionString = configuration.GetConnectionString("Default");
            var currentTenant = serviceProvider.GetService<CrestCreates.MultiTenancy.Abstract.ICurrentTenant>();
            var connectionString = currentTenant?.Tenant?.ConnectionString;
            var hostTenantName = configuration["SeedIdentity:TenantId"] ?? "host";
            var isHostTenant = string.Equals(
                currentTenant?.Tenant?.Name,
                hostTenantName,
                StringComparison.OrdinalIgnoreCase);
            if (currentTenant?.Id is not null && !isHostTenant)
            {
                if (string.IsNullOrWhiteSpace(connectionString))
                {
                    throw new InvalidOperationException(
                        "SaaSHelpdesk tenant data requires an isolated database connection; shared-database tenant isolation is not configured.");
                }

                DatabaseTargetKey.RequireExplicitSchema(new NpgsqlConnectionStringBuilder(connectionString));
                if (IsSharedDatabaseTarget(connectionString, defaultConnectionString))
                {
                    throw new InvalidOperationException(
                        "SaaSHelpdesk tenant data cannot use the host database target; configure an isolated database or schema.");
                }
            }

            connectionString ??= defaultConnectionString;
            options.UseNpgsql(connectionString);
            if (currentTenant is not null)
            {
                options.AddInterceptors(new TenantDatabaseReservationInterceptor(configuration, currentTenant));
            }
        });

        // PostgreSQL-specific framework services (OpenIddictDbContext, IEfCoreDbContextOptionsContributor, ITenantDatabaseInitializer)
        services.AddCrestCreatesEfCorePostgreSql();
        services.AddSingleton<TenantDatabaseIsolationService>();
        services.AddHostedService(serviceProvider => serviceProvider.GetRequiredService<TenantDatabaseIsolationService>());

        services.AddUnitOfWork(OrmProvider.EfCore);
        services.AddEfCoreUnitOfWork();
        services.AddScoped<DbContext>(sp => sp.GetRequiredService<HelpdeskDbContext>());
        services.AddScoped<IEntityFrameworkCoreDbContext>(sp =>
            new EfCoreDbContextAdapter(sp.GetRequiredService<HelpdeskDbContext>()));
        services.AddScoped<IDataBaseContext>(sp =>
            sp.GetRequiredService<IEntityFrameworkCoreDbContext>());
        services.AddScoped(typeof(CrestCreates.Domain.Repositories.IRepository<,>), typeof(DomainRepositoryAdapter<,>));
        services.AddScoped(typeof(ICrestRepositoryBase<,>), typeof(EfCoreRepository<,>));
        services.AddScoped<ICrestRepositoryBase<SaaSHelpdesk.Domain.Entities.Category, Guid>, HelpdeskCategoryRepository>();

        // Authorization truth lives in the host permission directory; grant reads and writes must
        // never route through the request tenant's database context.
        services.AddScoped<HelpdeskPermissionDirectory>(serviceProvider =>
        {
            var configuration = serviceProvider.GetRequiredService<IConfiguration>();
            var connectionString = configuration.GetConnectionString("Default")
                ?? throw new InvalidOperationException(
                    "ConnectionStrings:Default is required for the Helpdesk permission directory.");
            return new HelpdeskPermissionDirectory(new HelpdeskDbContext(
                new DbContextOptionsBuilder<HelpdeskDbContext>().UseNpgsql(connectionString).Options));
        });
        services.Replace(ServiceDescriptor.Scoped<IPermissionGrantRepository>(serviceProvider =>
            new PermissionGrantRepository(
                new EfCoreDbContextAdapter(
                    serviceProvider.GetRequiredService<HelpdeskPermissionDirectory>().Context),
                serviceProvider.GetRequiredService<CrestCreates.MultiTenancy.Abstract.ICurrentTenant>(),
                serviceProvider.GetRequiredService<CrestCreates.Domain.DataFilter.DataFilterState>())));

        // Framework repositories
        services.AddScoped<IRoleRepository, RoleRepository>();
        services.AddScoped<ITenantRepository, HelpdeskTenantRepository>();
        services.AddScoped<TenantManager>();
        services.AddScoped<ITenantManager>(serviceProvider => new HelpdeskTenantManager(
            serviceProvider.GetRequiredService<TenantManager>(),
            serviceProvider.GetRequiredService<ITenantRepository>(),
            serviceProvider.GetRequiredService<ITenantDatabaseStore>(),
            serviceProvider.GetRequiredService<IConfiguration>()));
        services.AddScoped<IUserRepository, UserRepository>();
        services.AddScoped<IUserRoleRepository, UserRoleRepository>();
        services.AddScoped<IRefreshTokenRepository, RefreshTokenRepository>();
        services.AddScoped<IIdentitySecurityLogRepository, IdentitySecurityLogRepository>();
        services.AddScoped<IAuditLogRepository, AuditLogRepository>();

        // Tenant infrastructure — override framework defaults for Npgsql (PostgreSQL)
        services.RemoveAll<Func<string, DbContext>>();
        services.AddSingleton<Func<string, DbContext>>(connectionString =>
        {
            var options = new DbContextOptionsBuilder<HelpdeskDbContext>()
                .UseNpgsql(connectionString)
                .Options;
            return new HelpdeskDbContext(options);
        });
        services.TryAddScoped<ITenantSchemaMigrator, EfCoreTenantSchemaMigrator>();
        services.AddScoped<ITenantInitializationStore, EfCoreTenantInitializationStore>();
        services.AddSingleton<ITenantDatabaseStore, TenantDatabaseIsolationStore>();
        services.AddScoped<ITenantMigrationTargetGuard, HelpdeskTenantMigrationTargetGuard>();

        // Source-generated JSON metadata for OpenAPI schema generation (AoT/trimming compatibility)
        services.AddSingleton<IOpenApiJsonTypeInfoContributor, JsonTypeInfoContributor<DictionaryJsonContext>>();

        services.AddScoped<ITicketRepository, TicketRepository>();

        services.AddSettingManagementEfCore();

        // Register host migration and seeding runner
        services.AddSingleton<IEnumerable<Type>>(_ => new List<Type>
        {
            typeof(HelpdeskDbContext),
            typeof(OpenIddictDbContext)
        });
        services.AddSingleton<HostMigrationAndSeedRunner>();

        // Register demo data seeder
        services.AddScoped<IDataSeeder, DemoDataSeeder>();
        services.AddScoped<IDataSeeder, HostIdentityDataSeeder>();
        services.AddScoped<IDataSeeder, HelpdeskPermissionSeeder>();
        services.AddScoped<HelpdeskDirectoryPermissionBackfill>();
        services.AddScoped<ITenantDataSeedContributor, HelpdeskTenantPortalGrantContributor>();
    }

    private static bool IsSharedDatabaseTarget(string tenantConnectionString, string? hostConnectionString)
    {
        if (string.IsNullOrWhiteSpace(hostConnectionString))
        {
            return false;
        }

        var tenant = DatabaseTargetKey.Create(tenantConnectionString);
        var host = DatabaseTargetKey.Create(hostConnectionString);
        return string.Equals(tenant, host, StringComparison.Ordinal);
    }
}
