using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Application.Contracts.DTOs.Common;
using CrestCreates.Application.Contracts.Query;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.Capability.Abstractions;
using CrestCreates.Core.Abstractions.Identity;
using CrestCreates.Data.Abstractions;
using CrestCreates.Data.PalORM.Extensions;
using CrestCreates.Data.PalORM.UnitOfWork;
using CrestCreates.Domain.DataFilter;
using CrestCreates.Domain.DomainEvents;
using CrestCreates.Domain.Exceptions;
using CrestCreates.Domain.Repositories;
using CrestCreates.Domain.Shared.DataFilter;
using CrestCreates.Domain.Shared.DTOs;
using CrestCreates.Domain.Shared.Enums;
using CrestCreates.Domain.Shared.Exceptions;
using CrestCreates.Domain.UnitOfWork;
using CrestCreates.DynamicApi;
using CrestCreates.GeneratedCrud.PalOrmFixture.Domain;
using CrestCreates.GeneratedCrud.PalOrmFixture.Domain.PalOrm.Mappings;
using CrestCreates.GeneratedCrud.PalOrmFixture.Domain.PalOrm.Repositories;
using CrestCreates.GeneratedCrud.PalOrmFixture.Feature.Items;
using CrestCreates.GeneratedCrud.PalOrmFixture.Feature.Items.Contracts;
using CrestCreates.GeneratedCrud.PalOrmFixture.Feature.Items.Services;
using CrestCreates.GeneratedCrud.PalOrmFixture.SecondFeature.Tags;
using CrestCreates.GeneratedCrud.PalOrmFixture.SecondFeature.Tags.Contracts;
using CrestCreates.GeneratedCrud.PalOrmFixture.SecondFeature.Tags.Services;
using CrestCreates.MultiTenancy.Abstract;
using CrestCreates.TestServices;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;
using PalORM;
using PalORM.PostgreSql;
using Xunit;
using FeatureActivation = CrestCreates.Generated.CrestCreates_GeneratedCrud_PalOrmFixture_Feature.GeneratedCrudActivation;
using SecondFeatureActivation = CrestCreates.Generated.CrestCreates_GeneratedCrud_PalOrmFixture_SecondFeature.GeneratedCrudActivation;

namespace CrestCreates.IntegrationTests.PalOrm;

/// <summary>
/// #197 P4 S6 (D9 G4): the generated PalORM CRUD surface end to end on the dedicated PostgreSQL 16
/// instance (cc-197-pg, CREST_PALORM_TEST_PG_CONNECTION). One isolated schema per test
/// (palcrud_{guid}, DROP CASCADE on dispose). The generated AppService is exercised through the
/// public contract only: writes run under the woven [UnitOfWorkMo] kernel without an ambient scope
/// (the host registers the UoW, the service owns its transaction), reads run inside an explicit
/// started unit of work (the PalORM typed seam requires the active session). Raw SQL observes the
/// real rows; the generated mapping description is diffed against information_schema for D9 drift.
/// </summary>
public sealed class PalOrmGeneratedCrudContractTests : IAsyncLifetime
{
    private const string TenantA = "tenant-a";
    private const string TenantB = "tenant-b";
    private static readonly Guid UserOne = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid UserTwo = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid OrgOne = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid OwnerOne = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly Guid OwnerTwo = Guid.Parse("55555555-5555-5555-5555-555555555555");
    private static readonly DateTime SeedBase = new(2026, 11, 1, 8, 0, 0, DateTimeKind.Utc);

    private readonly string _postgres = ExternalTestServices.RequiredConnectionString(
        "CREST_PALORM_TEST_PG_CONNECTION", "PostgreSQL 16");

    private readonly string _schema = $"palcrud_{Guid.NewGuid():N}";
    private readonly RecordingDomainEventPublisher _events = new();
    private readonly DataFilterState _dataFilter = new();
    private readonly FixedCurrentTenant _tenant = new();
    private readonly SwitchableCurrentUser _user = new();
    private ServiceProvider _provider = null!;

    private string ConnectionString =>
        $"{_postgres};Search Path={_schema};Application Name=crest-palorm-generated-crud-contract;Pooling=false";

    public async Task InitializeAsync()
    {
        ExecuteRaw(PalOrmGeneratedCrudSchema.CreateSql(_schema));
        _provider = BuildProvider();
        await Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await _provider.DisposeAsync();
        ExecuteRaw($"DROP SCHEMA IF EXISTS \"{_schema}\" CASCADE");
    }

    #region 双 Feature 激活与 JSON 闭合

    [Fact]
    public async Task Generated_palorm_features_activate_idempotently_and_close_their_json_roots()
    {
        using var scope = _provider.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<PalItemAppService>();
        Assert.Same(service, scope.ServiceProvider.GetRequiredService<IPalItemAppService>());
        var tagService = scope.ServiceProvider.GetRequiredService<PalTagAppService>();
        Assert.Same(tagService, scope.ServiceProvider.GetRequiredService<IPalTagAppService>());

        // Both activation calls per assembly collapsed: exactly one contribution set per assembly.
        Assert.Equal(2, _provider.GetServices<ICapabilityHandlerModule>().Count());
        Assert.Equal(2, _provider.GetServices<CapabilityEndpointContribution>().Count());
        Assert.Equal(2, _provider.GetServices<IPermissionDefinitionProvider>().Count());
        Assert.Equal(2, _provider.GetServices<IConfigureOptions<JsonOptions>>().Count());

        var options = _provider.GetRequiredService<IOptions<JsonOptions>>().Value;
        var contextAssemblies = options.SerializerOptions.TypeInfoResolverChain
            .Where(resolver => resolver.GetType().Name == "CrestCreatesCrudJsonSerializerContext")
            .Select(resolver => resolver.GetType().Assembly.GetName().Name)
            .ToList();
        Assert.Equal(2, contextAssemblies.Count);
        Assert.Contains("CrestCreates.GeneratedCrud.PalOrmFixture.Feature", contextAssemblies);
        Assert.Contains("CrestCreates.GeneratedCrud.PalOrmFixture.SecondFeature", contextAssemblies);

        var dto = new PalItemDto
        {
            Id = Guid.NewGuid(),
            TenantId = TenantA,
            Name = "wire",
            Price = 3.25m,
            Stock = 4,
            IsActive = true,
            Status = PalItemStatus.Active,
            ConcurrencyStamp = "stamp",
            CreationTime = SeedBase
        };
        var json = JsonSerializer.Serialize(dto, options.SerializerOptions);
        Assert.Contains("\"name\":\"wire\"", json);
        Assert.Contains("\"status\":\"Active\"", json);

        var pagedJson = JsonSerializer.Serialize(
            new PagedResultDto<PalItemDto>(new[] { dto }, 1, 0, 10), options.SerializerOptions);
        Assert.Contains("\"items\":", pagedJson);
        Assert.Contains("\"totalCount\":1", pagedJson);

        // The second feature answers on its own typed PalORM seam with the enforced predicates.
        UseUser(UserOne, TenantA, DataScope.Tenant);
        var tagPage = await InReadScopeAsync(sp =>
            sp.GetRequiredService<PalTagAppService>().GetListAsync(new PalTagListRequestDto { PageIndex = 0, PageSize = 10 }));
        Assert.Empty(tagPage.Items);
        Assert.Equal(0, tagPage.TotalCount);
    }

    #endregion

    #region 写路径：创建/更新/删除 + 并发戳矩阵

    [Fact]
    public async Task Generated_write_paths_rotate_the_stamp_and_soft_delete_under_the_woven_unit_of_work()
    {
        UseUser(UserOne, TenantA, DataScope.Tenant);

        PalItemDto created;
        await using (var scope = _provider.CreateAsyncScope())
        {
            created = await scope.ServiceProvider.GetRequiredService<PalItemAppService>().CreateAsync(new CreatePalItemDto
            {
                Name = "created",
                Description = null,
                Price = 9.50m,
                Stock = 7,
                IsActive = true,
                OwnerId = null,
                Status = PalItemStatus.Draft,
                OrganizationId = null
            });
        }

        Assert.NotEqual(Guid.Empty, created.Id);
        Assert.Equal(TenantA, created.TenantId);
        Assert.Equal(UserOne, created.CreatorId);
        Assert.Equal(string.Empty, created.ConcurrencyStamp);
        Assert.True(created.CreationTime > DateTime.UtcNow.AddMinutes(-2));

        var inserted = ReadItemRow(created.Id)!;
        Assert.Equal(TenantA, inserted.TenantId);
        Assert.Equal(UserOne, inserted.CreatorId);
        Assert.Equal("created", inserted.Name);
        Assert.False(inserted.IsDeleted);

        var fetched = await InReadScopeAsync(sp => sp.GetRequiredService<PalItemAppService>().GetByIdAsync(created.Id));
        Assert.NotNull(fetched);
        Assert.Equal("created", fetched!.Name);

        var listBefore = await SearchAsync(new PalItemListRequestDto { PageIndex = 0, PageSize = 10 });
        Assert.Equal(1, listBefore.TotalCount);
        Assert.Equal("created", listBefore.Items[0].Name);

        PalItemDto updated;
        await using (var scope = _provider.CreateAsyncScope())
        {
            updated = await scope.ServiceProvider.GetRequiredService<PalItemAppService>().UpdateAsync(created.Id, new UpdatePalItemDto
            {
                Name = "renamed",
                Description = "updated",
                Price = 19.50m,
                Stock = 8,
                IsActive = false,
                OwnerId = OwnerTwo,
                Status = PalItemStatus.Active,
                OrganizationId = OrgOne,
                ConcurrencyStamp = created.ConcurrencyStamp
            });
        }

        Assert.Equal("renamed", updated.Name);
        Assert.False(string.IsNullOrWhiteSpace(updated.ConcurrencyStamp));
        Assert.NotEqual(created.ConcurrencyStamp, updated.ConcurrencyStamp);
        Assert.NotNull(updated.LastModificationTime);
        Assert.Equal(UserOne, updated.LastModifierId);

        var afterUpdate = ReadItemRow(created.Id)!;
        Assert.Equal(updated.ConcurrencyStamp, afterUpdate.ConcurrencyStamp);
        Assert.Equal(UserOne, afterUpdate.CreatorId);
        Assert.Equal(OrgOne, afterUpdate.OrganizationId);
        Assert.Equal(nameof(PalItemStatus.Active), afterUpdate.Status);
        Assert.Equal(19.50m, afterUpdate.Price);

        // A stale writer loses at the repository seam and mutates nothing.
        await RunInStartedUnitOfWorkAsync(async sp =>
        {
            var repository = sp.GetRequiredService<ICrestRepositoryBase<PalItem, Guid>>();
            var entity = await repository.GetAsync(created.Id);
            Assert.NotNull(entity);
            entity!.ConcurrencyStamp = "stale-stamp";
            entity.Name = "loser";
            await Assert.ThrowsAsync<CrestConcurrencyException>(() => repository.UpdateAsync(entity));
        });
        Assert.Equal("renamed", ReadItemRow(created.Id)!.Name);

        // Delete requires the expected stamp; a missing or stale stamp writes nothing.
        await using (var scope = _provider.CreateAsyncScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<PalItemAppService>();
            await Assert.ThrowsAsync<CrestPreconditionRequiredException>(() => service.DeleteAsync(created.Id));
            await Assert.ThrowsAsync<CrestConcurrencyException>(
                () => service.DeleteAsync(created.Id, "stale-delete-stamp"));
        }
        Assert.False(ReadItemRow(created.Id)!.IsDeleted);

        await using (var scope = _provider.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<PalItemAppService>()
                .DeleteAsync(created.Id, updated.ConcurrencyStamp);
        }

        var deleted = ReadItemRow(created.Id)!;
        Assert.True(deleted.IsDeleted);
        Assert.NotNull(deleted.DeletionTime);
        Assert.Equal(UserOne, deleted.DeleterId);

        await Assert.ThrowsAsync<CrestEntityNotFoundException>(
            () => InReadScopeAsync(sp => sp.GetRequiredService<PalItemAppService>().GetByIdAsync(created.Id)));
        var listAfter = await SearchAsync(new PalItemListRequestDto { PageIndex = 0, PageSize = 10 });
        Assert.Equal(0, listAfter.TotalCount);
    }

    #endregion

    #region 查询面：过滤/排序/分页全矩阵 + 拒绝面

    [Fact]
    public async Task Generated_search_translates_the_filter_sort_and_page_matrix_through_the_palorm_seam()
    {
        UseUser(UserTwo, TenantA, DataScope.Tenant);
        SeedSearchMatrix();

        Assert.Equal(new[] { "gamma" }, await NamesAsync("Name", FilterOperator.Equals, "gamma"));
        Assert.Equal(
            new[] { "alpha", "beta", "delta", "epsilon", "omega" },
            await NamesAsync("Name", FilterOperator.NotEquals, "gamma"));
        Assert.Equal(
            new[] { "alpha", "beta", "delta", "gamma", "omega" },
            await NamesAsync("Name", FilterOperator.Contains, "a"));
        Assert.Equal(new[] { "delta" }, await NamesAsync("Name", FilterOperator.StartsWith, "de"));
        Assert.Equal(new[] { "beta", "delta" }, await NamesAsync("Name", FilterOperator.EndsWith, "ta"));
        Assert.Equal(
            new[] { "delta", "epsilon", "omega" },
            await NamesAsync("Stock", FilterOperator.GreaterThan, 30));
        Assert.Equal(
            new[] { "alpha", "beta", "gamma" },
            await NamesAsync("Stock", FilterOperator.LessThanOrEqual, 30));
        Assert.Equal(new[] { "delta" }, await NamesAsync("Price", FilterOperator.Equals, 40.75m));
        Assert.Equal(
            new[] { "epsilon", "omega" },
            await NamesAsync("Price", FilterOperator.GreaterThanOrEqual, 50.00m));
        Assert.Equal(
            new[] { "alpha", "gamma", "omega" },
            await NamesAsync("OwnerId", FilterOperator.Equals, OwnerOne));
        Assert.Equal(
            new[] { "alpha", "epsilon", "gamma", "omega" },
            await NamesAsync("IsActive", FilterOperator.Equals, true));
        Assert.Equal(
            new[] { "beta", "gamma", "omega" },
            await NamesAsync("Status", FilterOperator.Equals, JsonScalar("Active")));
        Assert.Equal(
            new[] { "alpha", "delta", "epsilon" },
            await NamesAsync("Status", FilterOperator.In, JsonArray("Draft", "Retired")));
        Assert.Equal(
            new[] { "delta", "epsilon", "omega" },
            await NamesAsync("CreationTime", FilterOperator.GreaterThan, SeedBase.AddHours(3)));
        Assert.Equal(
            new[] { "alpha", "beta" },
            await NamesAsync("CreationTime", FilterOperator.LessThan, SeedBase.AddHours(3)));
        Assert.Equal(
            new[] { "alpha", "epsilon" },
            await NamesAsync("Name", FilterOperator.In, new[] { "alpha", "epsilon" }));
        Assert.Equal(
            new[] { "beta", "delta", "gamma", "omega" },
            await NamesAsync("Name", FilterOperator.NotIn, new[] { "alpha", "epsilon" }));
        Assert.Equal(new[] { "beta", "delta" }, await NamesAsync("Description", FilterOperator.IsNull, null));
        Assert.Equal(
            new[] { "alpha", "epsilon", "gamma", "omega" },
            await NamesAsync("Description", FilterOperator.IsNotNull, null));

        var priced = await SearchAsync(new PalItemListRequestDto
        {
            PageIndex = 0,
            PageSize = 10,
            Sorts = new List<SortDescriptor> { new("Price", SortDirection.Descending) }
        });
        Assert.Equal(
            new[] { "omega", "epsilon", "delta", "gamma", "beta", "alpha" },
            priced.Items.Select(item => item.Name));

        // No sort descriptors means the stable default: CreationTime desc, Id desc.
        var defaulted = await SearchAsync(new PalItemListRequestDto { PageIndex = 0, PageSize = 10 });
        Assert.Equal(
            new[] { "omega", "epsilon", "delta", "gamma", "beta", "alpha" },
            defaulted.Items.Select(item => item.Name));

        var page = await SearchAsync(new PalItemListRequestDto
        {
            PageIndex = 1,
            PageSize = 2,
            Sorts = new List<SortDescriptor> { new("Price", SortDirection.Descending) }
        });
        Assert.Equal(6, page.TotalCount);
        Assert.Equal(1, page.PageIndex);
        Assert.Equal(2, page.PageSize);
        Assert.Equal(new[] { "delta", "gamma" }, page.Items.Select(item => item.Name));

        var unknownField = await Assert.ThrowsAsync<QueryPlanException>(() =>
            SearchAsync(Request(new FilterDescriptor("Ghost", FilterOperator.Equals, "x"))));
        Assert.Equal("Crest.Crud.InvalidFilterField", unknownField.ErrorCode);

        var unsupportedOperator = await Assert.ThrowsAsync<QueryPlanException>(() =>
            SearchAsync(Request(new FilterDescriptor("Name", FilterOperator.GreaterThan, "a"))));
        Assert.Equal("Crest.Crud.UnsupportedFilterOperator", unsupportedOperator.ErrorCode);

        var invalidSort = await Assert.ThrowsAsync<QueryPlanException>(() =>
            SearchAsync(new PalItemListRequestDto
            {
                PageIndex = 0,
                PageSize = 10,
                Sorts = new List<SortDescriptor> { new("Ghost", SortDirection.Ascending) }
            }));
        Assert.Equal("Crest.Crud.InvalidSortField", invalidSort.ErrorCode);
    }

    #endregion

    #region 租户 / 软删 / 数据权限隔离

    [Fact]
    public async Task Tenant_soft_delete_and_data_scope_isolation_hold_on_the_typed_seam()
    {
        var mineOne = Guid.NewGuid();
        var mineTwo = Guid.NewGuid();
        var others = Guid.NewGuid();
        var deleted = Guid.NewGuid();
        var foreign = Guid.NewGuid();

        SeedItem(mineOne, name: "mine-1", creatorId: UserOne, creationTime: SeedBase.AddHours(1));
        SeedItem(others, name: "other-1", creatorId: UserTwo, creationTime: SeedBase.AddHours(2));
        SeedItem(deleted, name: "deleted-1", creatorId: UserOne, isDeleted: true, creationTime: SeedBase.AddHours(3));
        SeedItem(mineTwo, name: "mine-2", creatorId: UserOne, creationTime: SeedBase.AddHours(4));
        SeedItem(foreign, tenantId: TenantB, name: "foreign-1", creatorId: UserOne, creationTime: SeedBase.AddHours(5));

        UseUser(UserTwo, TenantA, DataScope.Tenant);
        var tenantPage = await SearchAsync(new PalItemListRequestDto { PageIndex = 0, PageSize = 10 });
        Assert.Equal(3, tenantPage.TotalCount);
        Assert.Equal(
            new[] { "mine-1", "mine-2", "other-1" },
            tenantPage.Items.Select(item => item.Name).OrderBy(name => name, StringComparer.Ordinal));

        UseUser(UserOne, TenantA, DataScope.Self);
        var selfPage = await SearchAsync(new PalItemListRequestDto { PageIndex = 0, PageSize = 10 });
        Assert.Equal(2, selfPage.TotalCount);
        Assert.Equal(
            new[] { "mine-1", "mine-2" },
            selfPage.Items.Select(item => item.Name).OrderBy(name => name, StringComparer.Ordinal));

        UseUser(UserTwo, TenantB, DataScope.Tenant);
        var foreignPage = await SearchAsync(new PalItemListRequestDto { PageIndex = 0, PageSize = 10 });
        Assert.Equal(1, foreignPage.TotalCount);
        Assert.Equal("foreign-1", foreignPage.Items[0].Name);

        UseUser(UserTwo, TenantA, DataScope.Tenant);
        await Assert.ThrowsAsync<CrestEntityNotFoundException>(
            () => InReadScopeAsync(sp => sp.GetRequiredService<PalItemAppService>().GetByIdAsync(foreign)));
        await Assert.ThrowsAsync<CrestEntityNotFoundException>(
            () => InReadScopeAsync(sp => sp.GetRequiredService<PalItemAppService>().GetByIdAsync(deleted)));

        // Cross-tenant update resolves to not-found before any write reaches the row.
        await using (var scope = _provider.CreateAsyncScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<PalItemAppService>();
            await Assert.ThrowsAsync<CrestEntityNotFoundException>(() => service.UpdateAsync(foreign, new UpdatePalItemDto
            {
                Name = "hijack",
                ConcurrencyStamp = "seed-stamp-0"
            }));
        }
        Assert.Equal("foreign-1", ReadItemRow(foreign)!.Name);
        Assert.Equal("deleted-1", ReadItemRow(deleted)!.Name);
    }

    #endregion

    #region 映射描述 vs 真实表列集（D9 漂移）

    [Fact]
    public void Mapping_description_matches_the_real_table_and_reports_column_drift()
    {
        Assert.Equal("pal_generated_item", PalItemPalOrmMapping.TableName);
        Assert.Equal("Id", PalItemPalOrmMapping.KeyProperty);
        Assert.Equal("id", PalItemPalOrmMapping.KeyColumn);
        Assert.Equal(18, PalItemPalOrmMapping.PropertyColumns.Count);

        var actualColumns = ReadTableColumns("pal_generated_item");
        Assert.Equal(18, actualColumns.Count);
        var drift = ComputeColumnDrift(PalItemPalOrmMapping.PropertyColumns, actualColumns);
        Assert.Empty(drift.Missing);
        Assert.Empty(drift.Extra);

        ExecuteRaw(PalOrmGeneratedCrudSchema.CreateDriftSql(_schema));

        var driftedColumns = ReadTableColumns("pal_generated_drift");
        Assert.Equal(18, driftedColumns.Count);
        var drifted = ComputeColumnDrift(PalItemPalOrmMapping.PropertyColumns, driftedColumns);
        Assert.Equal(new[] { "concurrency_stamp", "description" }, drifted.Missing);
        Assert.Equal(new[] { "concurrency_stamp_legacy", "ghost" }, drifted.Extra);
    }

    #endregion

    #region 负控：非 PalORM typed seam fail-closed

    [Fact]
    public async Task Palorm_reads_fail_closed_without_the_typed_query_seam()
    {
        await using var provider = BuildProvider(registerPalOrmRepositories: false);
        await using var scope = provider.CreateAsyncScope();

        var itemService = scope.ServiceProvider.GetRequiredService<PalItemAppService>();
        var getRefusal = await Assert.ThrowsAsync<InvalidOperationException>(
            () => itemService.GetByIdAsync(Guid.NewGuid()));
        Assert.Contains("IPalOrmQuerySource", getRefusal.Message, StringComparison.Ordinal);

        var listRefusal = await Assert.ThrowsAsync<InvalidOperationException>(
            () => itemService.GetListAsync(new PalItemListRequestDto { PageIndex = 0, PageSize = 10 }));
        Assert.Contains("IPalOrmQuerySource", listRefusal.Message, StringComparison.Ordinal);

        var tagService = scope.ServiceProvider.GetRequiredService<PalTagAppService>();
        var tagRefusal = await Assert.ThrowsAsync<InvalidOperationException>(
            () => tagService.GetListAsync(new PalTagListRequestDto { PageIndex = 0, PageSize = 10 }));
        Assert.Contains("IPalOrmQuerySource", tagRefusal.Message, StringComparison.Ordinal);
    }

    #endregion

    #region 读路径自带 UoW 帧

    /// <summary>
    /// PR #208 round 2 (N1): the generated PalORM read methods carry their own [UnitOfWorkMo] frame.
    /// Called without an ambient unit of work — the shape of an HTTP GET — the read opens its own
    /// scope instead of failing the repository's active-session requirement.
    /// </summary>
    [Fact]
    public async Task Generated_palorm_reads_open_their_own_unit_of_work()
    {
        UseUser(UserOne, TenantA, DataScope.Tenant);

        PalItemDto created;
        await using (var scope = _provider.CreateAsyncScope())
        {
            created = await scope.ServiceProvider.GetRequiredService<PalItemAppService>().CreateAsync(new CreatePalItemDto
            {
                Name = "no-ambient-read",
                Description = null,
                Price = 1.25m,
                Stock = 2,
                IsActive = true,
                OwnerId = null,
                Status = PalItemStatus.Draft,
                OrganizationId = null
            });
        }

        await using (var scope = _provider.CreateAsyncScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<PalItemAppService>();

            // No manager.BeginScope: the woven read frame must supply the session by itself.
            var fetched = await service.GetByIdAsync(created.Id);
            Assert.NotNull(fetched);
            Assert.Equal("no-ambient-read", fetched!.Name);

            var page = await service.GetListAsync(new PalItemListRequestDto { PageIndex = 0, PageSize = 10 });
            Assert.Equal(1, page.TotalCount);
        }
    }

    #endregion

    #region 装配与读作用域

    private ServiceProvider BuildProvider(bool registerPalOrmRepositories = true)
    {
        var services = new ServiceCollection();
        services.AddOptions();
        services.AddSingleton<IDomainEventPublisher>(_events);
        services.AddSingleton<IPermissionChecker, AllowAllPermissionChecker>();
        services.AddSingleton<ICurrentUser>(_user);
        services.AddSingleton<ICurrentTenant>(_tenant);
        services.AddSingleton<IDataPermissionFilter, PassThroughDataPermissionFilter>();
        services.AddSingleton(_dataFilter);
        services.AddUnitOfWork();
        services.AddPalOrmUnitOfWork<PostgreSqlProvider>(_ => new DbOptions
        {
            ConnectionString = ConnectionString,
            ConnectionTimeout = TimeSpan.FromSeconds(5),
            CommandTimeout = TimeSpan.FromSeconds(5),
            MaxRetries = 0,
            CircuitBreakerThreshold = 0
        });

        if (registerPalOrmRepositories)
        {
            services.AddScoped<ICrestRepositoryBase<PalItem, Guid>>(sp => new PalItemRepository<PostgreSqlProvider>(
                sp.GetRequiredService<PalOrmUnitOfWork<PostgreSqlProvider>>(),
                _tenant,
                _user,
                currentUserProvider: null,
                _dataFilter));
            services.AddScoped<ICrestRepositoryBase<PalTag, Guid>>(sp => new PalTagRepository<PostgreSqlProvider>(
                sp.GetRequiredService<PalOrmUnitOfWork<PostgreSqlProvider>>(),
                _tenant,
                _user,
                currentUserProvider: null,
                _dataFilter));
        }
        else
        {
            services.AddScoped<ICrestRepositoryBase<PalItem, Guid>>(_ => new SeamlessRepository<PalItem>());
            services.AddScoped<ICrestRepositoryBase<PalTag, Guid>>(_ => new SeamlessRepository<PalTag>());
        }

        // Double activation proves idempotence by construction (TryAddScoped + TryAddEnumerable).
        FeatureActivation.AddGeneratedCrud(services);
        FeatureActivation.AddGeneratedCrud(services);
        SecondFeatureActivation.AddGeneratedCrud(services);
        SecondFeatureActivation.AddGeneratedCrud(services);

        return services.BuildServiceProvider();
    }

    private void UseUser(Guid id, string tenantId, DataScope scope)
    {
        _user.Id = id.ToString();
        _user.UserName = $"user-{id:N}";
        _user.IsAuthenticated = true;
        _user.TenantId = tenantId;
        _user.DataScopeValue = (int)scope;
        _tenant.Id = tenantId;
    }

    /// <summary>
    /// 读作用域：Start/调用/Complete/释放在同一调用帧内完成（B3 帧化约束）。生成读方法本身也带
    /// [UnitOfWorkMo]（PalORM 分支），此包装覆盖「读方法加入外层事务作用域」的组合语义；无环境
    /// 作用域的直读由 Generated_palorm_reads_open_their_own_unit_of_work 覆盖。
    /// </summary>
    private async Task<T> InReadScopeAsync<T>(Func<IServiceProvider, Task<T>> body)
    {
        await using var scope = _provider.CreateAsyncScope();
        var manager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
        var unitOfWorkScope = manager.BeginScope();
        await unitOfWorkScope.StartAsync();
        try
        {
            var result = await body(scope.ServiceProvider);
            await unitOfWorkScope.CompleteAsync();
            return result;
        }
        finally
        {
            await unitOfWorkScope.DisposeAsync();
        }
    }

    private async Task RunInStartedUnitOfWorkAsync(Func<IServiceProvider, Task> body)
    {
        await using var scope = _provider.CreateAsyncScope();
        var manager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
        var unitOfWorkScope = manager.BeginScope();
        await unitOfWorkScope.StartAsync();
        try
        {
            await body(scope.ServiceProvider);
        }
        finally
        {
            await unitOfWorkScope.DisposeAsync();
        }
    }

    private Task<PagedResultDto<PalItemDto>> SearchAsync(PalItemListRequestDto request)
        => InReadScopeAsync(sp => sp.GetRequiredService<PalItemAppService>().GetListAsync(request));

    private async Task<IReadOnlyList<string>> NamesAsync(string field, FilterOperator op, object? value)
    {
        var page = await SearchAsync(Request(new FilterDescriptor(field, op, value)));
        return page.Items.Select(item => item.Name).OrderBy(name => name, StringComparer.Ordinal).ToList();
    }

    private static PalItemListRequestDto Request(params FilterDescriptor[] filters) => new()
    {
        PageIndex = 0,
        PageSize = 100,
        Filters = filters.ToList()
    };

    private static JsonElement JsonScalar(string value) => JsonDocument.Parse($"\"{value}\"").RootElement;

    private static JsonElement JsonArray(params string[] values)
        => JsonDocument.Parse($"[{string.Join(",", values.Select(value => $"\"{value}\""))}]").RootElement;

    #endregion

    #region 播种与原始 SQL 观测（schema 限定，绕过生成面）

    private void SeedSearchMatrix()
    {
        SeedItem(Guid.NewGuid(), name: "alpha", description: "first item", price: 10.00m, stock: 10,
            isActive: true, ownerId: OwnerOne, status: PalItemStatus.Draft, creationTime: SeedBase.AddHours(1));
        SeedItem(Guid.NewGuid(), name: "beta", description: null, price: 20.50m, stock: 20,
            isActive: false, ownerId: OwnerTwo, status: PalItemStatus.Active, creationTime: SeedBase.AddHours(2));
        SeedItem(Guid.NewGuid(), name: "gamma", description: "third item", price: 30.00m, stock: 30,
            isActive: true, ownerId: OwnerOne, status: PalItemStatus.Active, creationTime: SeedBase.AddHours(3));
        SeedItem(Guid.NewGuid(), name: "delta", description: null, price: 40.75m, stock: 40,
            isActive: false, ownerId: null, status: PalItemStatus.Retired, creationTime: SeedBase.AddHours(4));
        SeedItem(Guid.NewGuid(), name: "epsilon", description: "fifth", price: 50.00m, stock: 50,
            isActive: true, ownerId: OwnerTwo, status: PalItemStatus.Draft, creationTime: SeedBase.AddHours(5));
        SeedItem(Guid.NewGuid(), name: "omega", description: "sixth", price: 60.25m, stock: 60,
            isActive: true, ownerId: OwnerOne, status: PalItemStatus.Active, creationTime: SeedBase.AddHours(6));
    }

    private void SeedItem(
        Guid id,
        string tenantId = TenantA,
        string name = "item",
        string? description = null,
        decimal price = 10.00m,
        int stock = 1,
        bool isActive = true,
        Guid? ownerId = null,
        PalItemStatus status = PalItemStatus.Draft,
        bool isDeleted = false,
        string stamp = "seed-stamp-0",
        Guid? creatorId = null,
        DateTime? creationTime = null)
    {
        ExecuteRaw(
            $"""
            INSERT INTO "{_schema}".pal_generated_item
                (id, tenant_id, name, description, price, stock, is_active, owner_id, status,
                 is_deleted, deletion_time, deleter_id, concurrency_stamp, creator_id, organization_id,
                 creation_time, last_modification_time, last_modifier_id)
            VALUES
                (@id, @tenant_id, @name, @description, @price, @stock, @is_active, @owner_id, @status,
                 @is_deleted, @deletion_time, @deleter_id, @stamp, @creator_id, @organization_id,
                 @creation_time, @last_modification_time, @last_modifier_id)
            """,
            ("id", id),
            ("tenant_id", tenantId),
            ("name", name),
            ("description", description),
            ("price", price),
            ("stock", stock),
            ("is_active", isActive),
            ("owner_id", ownerId),
            ("status", status.ToString()),
            ("is_deleted", isDeleted),
            ("deletion_time", isDeleted ? (creationTime ?? DateTime.UtcNow) : null),
            ("deleter_id", null),
            ("stamp", stamp),
            ("creator_id", creatorId),
            ("organization_id", null),
            ("creation_time", creationTime ?? SeedBase),
            ("last_modification_time", null),
            ("last_modifier_id", null));
    }

    private void ExecuteRaw(string sql, params (string Name, object? Value)[] parameters)
    {
        using var connection = new NpgsqlConnection(_postgres);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        command.ExecuteNonQuery();
    }

    private ItemRow? ReadItemRow(Guid id)
    {
        using var connection = new NpgsqlConnection(_postgres);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            $"""
            SELECT tenant_id, name, description, price, stock, is_active, owner_id, status,
                   is_deleted, deletion_time, deleter_id, concurrency_stamp, creator_id, organization_id,
                   creation_time, last_modification_time, last_modifier_id, id
            FROM "{_schema}".pal_generated_item
            WHERE id = @id
            """;
        command.Parameters.AddWithValue("id", id);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
            return null;

        return new ItemRow(
            reader.GetString(0),
            reader.GetString(1),
            reader.IsDBNull(2) ? null : reader.GetString(2),
            reader.GetDecimal(3),
            reader.GetInt32(4),
            reader.GetBoolean(5),
            reader.IsDBNull(6) ? null : reader.GetGuid(6),
            reader.GetString(7),
            reader.GetBoolean(8),
            reader.IsDBNull(9) ? null : reader.GetDateTime(9),
            reader.IsDBNull(10) ? null : reader.GetGuid(10),
            reader.GetString(11),
            reader.IsDBNull(12) ? null : reader.GetGuid(12),
            reader.IsDBNull(13) ? null : reader.GetGuid(13),
            reader.GetDateTime(14),
            reader.IsDBNull(15) ? null : reader.GetDateTime(15),
            reader.IsDBNull(16) ? null : reader.GetGuid(16),
            reader.GetGuid(17));
    }

    private List<string> ReadTableColumns(string tableName)
    {
        using var connection = new NpgsqlConnection(_postgres);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT column_name
            FROM information_schema.columns
            WHERE table_schema = @schema AND table_name = @table
            ORDER BY column_name
            """;
        command.Parameters.AddWithValue("schema", _schema);
        command.Parameters.AddWithValue("table", tableName);
        using var reader = command.ExecuteReader();
        var columns = new List<string>();
        while (reader.Read())
            columns.Add(reader.GetString(0));
        return columns;
    }

    private static (IReadOnlyList<string> Missing, IReadOnlyList<string> Extra) ComputeColumnDrift(
        IReadOnlyDictionary<string, string> propertyColumns,
        IReadOnlyList<string> actualColumns)
    {
        var mapped = propertyColumns.Values.OrderBy(column => column, StringComparer.Ordinal).ToList();
        var actual = actualColumns.OrderBy(column => column, StringComparer.Ordinal).ToList();
        var missing = mapped.Except(actual, StringComparer.Ordinal).OrderBy(c => c, StringComparer.Ordinal).ToList();
        var extra = actual.Except(mapped, StringComparer.Ordinal).OrderBy(c => c, StringComparer.Ordinal).ToList();
        return (missing, extra);
    }

    #endregion

    #region 测试桩

    private sealed record ItemRow(
        string TenantId,
        string Name,
        string? Description,
        decimal Price,
        int Stock,
        bool IsActive,
        Guid? OwnerId,
        string Status,
        bool IsDeleted,
        DateTime? DeletionTime,
        Guid? DeleterId,
        string ConcurrencyStamp,
        Guid? CreatorId,
        Guid? OrganizationId,
        DateTime CreationTime,
        DateTime? LastModificationTime,
        Guid? LastModifierId,
        Guid Id);

    /// <summary>可变当前用户：测试在用例中途切换身份/租户/数据范围（仓储按引用读取）。</summary>
    private sealed class SwitchableCurrentUser : ICurrentUser
    {
        public string Id { get; set; } = string.Empty;

        public string UserName { get; set; } = string.Empty;

        public bool IsAuthenticated { get; set; }

        public string TenantId { get; set; } = string.Empty;

        public string[] Roles { get; set; } = Array.Empty<string>();

        public Guid? OrganizationId { get; set; }

        public IReadOnlyList<Guid> OrganizationIds { get; set; } = Array.Empty<Guid>();

        public int DataScopeValue { get; set; }

        public bool IsSuperAdmin => false;

        public string FindClaimValue(string claimType) => string.Empty;

        public string[] FindClaimValues(string claimType) => Array.Empty<string>();

        public bool IsInRole(string roleName) => false;

        public bool IsInOrganization(Guid orgId) => OrganizationIds.Contains(orgId);
    }

    private sealed class AllowAllPermissionChecker : IPermissionChecker
    {
        public Task<bool> IsGrantedAsync(PermissionName permissionName) => Task.FromResult(true);

        public Task<MultiplePermissionGrantResult> IsGrantedAsync(IReadOnlyCollection<PermissionName> permissionNames)
            => Task.FromResult(new MultiplePermissionGrantResult(
                permissionNames.ToDictionary(name => name, _ => true)));

        public Task CheckAsync(PermissionName permissionName) => Task.CompletedTask;
    }

    private sealed class PassThroughDataPermissionFilter : IDataPermissionFilter
    {
        public Task<IQueryable<TEntity>> ApplyFilterAsync<TEntity>(IQueryable<TEntity> query)
            where TEntity : class => Task.FromResult(query);

        public Task<IQueryable<TEntity>> ApplyTenantFilterAsync<TEntity>(IQueryable<TEntity> query)
            where TEntity : class => Task.FromResult(query);

        public Task<IQueryable<TEntity>> ApplyOrganizationFilterAsync<TEntity>(IQueryable<TEntity> query)
            where TEntity : class => Task.FromResult(query);
    }

    /// <summary>负控桩：可解析但不暴露 PalORM typed seam，任何成员都不应被调用。</summary>
    private sealed class SeamlessRepository<TEntity> : ICrestRepositoryBase<TEntity, Guid>
        where TEntity : class
    {
        public IQueryable<TEntity> GetQueryable() => throw new NotImplementedException();

        public Task<List<TEntity>> GetListAsync(CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<List<TEntity>> GetListAsync(
            Expression<Func<TEntity, bool>> predicate,
            CancellationToken cancellationToken = default) => throw new NotImplementedException();

        public Task<List<TEntity>> GetListAsync(
            Expression<Func<TEntity, bool>> predicate,
            Expression<Func<TEntity, object>> orderBy,
            bool ascending = true,
            CancellationToken cancellationToken = default) => throw new NotImplementedException();

        public Task<TEntity?> GetAsync(Guid id, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<TEntity?> GetAsync(
            Expression<Func<TEntity, bool>> predicate,
            CancellationToken cancellationToken = default) => throw new NotImplementedException();

        public Task<TEntity> InsertAsync(TEntity entity, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<IEnumerable<TEntity>> InsertRangeAsync(
            IEnumerable<TEntity> entities,
            CancellationToken cancellationToken = default) => throw new NotImplementedException();

        public Task<TEntity> UpdateAsync(TEntity entity, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<IEnumerable<TEntity>> UpdateRangeAsync(
            IEnumerable<TEntity> entities,
            CancellationToken cancellationToken = default) => throw new NotImplementedException();

        public Task DeleteAsync(TEntity entity, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task DeleteAsync(Guid id, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task DeleteAsync(Guid id, string expectedStamp, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task DeleteRangeAsync(
            IEnumerable<TEntity> entities,
            CancellationToken cancellationToken = default) => throw new NotImplementedException();

        public Task DeleteRangeAsync(
            Expression<Func<TEntity, bool>> predicate,
            CancellationToken cancellationToken = default) => throw new NotImplementedException();

        public Task<PagedResult<TEntity>> GetPagedAsync(
            int pageIndex,
            int pageSize,
            CancellationToken cancellationToken = default) => throw new NotImplementedException();

        public Task<PagedResult<TEntity>> GetPagedAsync(
            int pageIndex,
            int pageSize,
            Expression<Func<TEntity, bool>> predicate,
            CancellationToken cancellationToken = default) => throw new NotImplementedException();

        public Task<PagedResult<TEntity>> GetPagedAsync(
            int pageIndex,
            int pageSize,
            Expression<Func<TEntity, bool>> predicate,
            Expression<Func<TEntity, object>> orderBy,
            bool ascending = true,
            CancellationToken cancellationToken = default) => throw new NotImplementedException();

        public Task<PagedResult<TEntity>> GetPagedAsync(
            int pageIndex,
            int pageSize,
            Expression<Func<TEntity, object>> orderBy,
            bool ascending = true,
            CancellationToken cancellationToken = default) => throw new NotImplementedException();

        public Task<long> GetCountAsync(CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<long> GetCountAsync(
            Expression<Func<TEntity, bool>> predicate,
            CancellationToken cancellationToken = default) => throw new NotImplementedException();

        public Task<bool> AnyAsync(CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<bool> AnyAsync(
            Expression<Func<TEntity, bool>> predicate,
            CancellationToken cancellationToken = default) => throw new NotImplementedException();

        public Task<bool> ExistsAsync(Guid id, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();
    }

    #endregion
}

/// <summary>
/// S6 夹具 DDL：生成面的 authored 列集（18 列，与 PalItemPalOrmMapping.PropertyColumns 逐列对应），
/// 以及列漂移探针（重命名 concurrency_stamp、移除 description、新增 ghost）。
/// </summary>
internal static class PalOrmGeneratedCrudSchema
{
    public static string CreateSql(string schema) => $$"""
        CREATE SCHEMA IF NOT EXISTS "{{schema}}";
        CREATE TABLE IF NOT EXISTS "{{schema}}".pal_generated_item (
            id UUID PRIMARY KEY,
            tenant_id TEXT NOT NULL,
            name TEXT NOT NULL,
            description TEXT NULL,
            price NUMERIC(18, 2) NOT NULL,
            stock INTEGER NOT NULL,
            is_active BOOLEAN NOT NULL,
            owner_id UUID NULL,
            status TEXT NOT NULL,
            is_deleted BOOLEAN NOT NULL,
            deletion_time TIMESTAMPTZ NULL,
            deleter_id UUID NULL,
            concurrency_stamp TEXT NOT NULL,
            creator_id UUID NULL,
            organization_id UUID NULL,
            creation_time TIMESTAMPTZ NOT NULL,
            last_modification_time TIMESTAMPTZ NULL,
            last_modifier_id UUID NULL
        );
        CREATE TABLE IF NOT EXISTS "{{schema}}".pal_generated_tag (
            id UUID PRIMARY KEY,
            name TEXT NOT NULL,
            creation_time TIMESTAMPTZ NOT NULL
        );
        """;

    public static string CreateDriftSql(string schema) => $$"""
        CREATE TABLE IF NOT EXISTS "{{schema}}".pal_generated_drift (
            id UUID PRIMARY KEY,
            tenant_id TEXT NOT NULL,
            name TEXT NOT NULL,
            price NUMERIC(18, 2) NOT NULL,
            stock INTEGER NOT NULL,
            is_active BOOLEAN NOT NULL,
            owner_id UUID NULL,
            status TEXT NOT NULL,
            is_deleted BOOLEAN NOT NULL,
            deletion_time TIMESTAMPTZ NULL,
            deleter_id UUID NULL,
            concurrency_stamp_legacy TEXT NOT NULL,
            creator_id UUID NULL,
            organization_id UUID NULL,
            creation_time TIMESTAMPTZ NOT NULL,
            last_modification_time TIMESTAMPTZ NULL,
            last_modifier_id UUID NULL,
            ghost TEXT NULL
        );
        """;
}
