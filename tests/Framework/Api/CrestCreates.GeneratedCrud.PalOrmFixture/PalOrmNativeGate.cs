using System.Text.Json;
using CrestCreates.Application.Contracts.DTOs.Common;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.Capability.Abstractions;
using CrestCreates.Data.Abstractions;
using CrestCreates.Domain.Exceptions;
using CrestCreates.Domain.Shared.Enums;
using CrestCreates.Domain.Shared.Exceptions;
using CrestCreates.DynamicApi;
using CrestCreates.GeneratedCrud.PalOrmFixture.Domain;
using CrestCreates.GeneratedCrud.PalOrmFixture.Feature.Items;
using CrestCreates.GeneratedCrud.PalOrmFixture.Feature.Items.Contracts;
using CrestCreates.GeneratedCrud.PalOrmFixture.Feature.Items.Services;
using CrestCreates.GeneratedCrud.PalOrmFixture.SecondFeature.Tags;
using CrestCreates.GeneratedCrud.PalOrmFixture.SecondFeature.Tags.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;

namespace CrestCreates.GeneratedCrud.PalOrmFixture;

/// <summary>
/// #197 P4 S7 native gate. Launched as <c>CrestCreates.GeneratedCrud.PalOrmFixture --palorm-gate</c>
/// inside the published NativeAOT process, it provisions one isolated PostgreSQL schema (cc-197-pg),
/// starts the real host (map-time JSON contract verification included) and drives the generated
/// PalORM CRUD matrix in-process: per-scenario <c>&lt;scenario&gt;:PASS</c> sentinels plus the total
/// sentinel. The matrix covers dual-Feature activation, create (including native Guid minting through
/// the repository's IEntityIdSetter path), get, filtered/sorted/paged search, default ordering,
/// stamp-rotating update, stale-stamp rejection with zero business, stamped soft delete, the
/// post-delete 404 shape, tenant isolation and the second Feature's create/read seam.
///
/// Mutation knob for the harness: <c>CREST_PALORM_GATE_MUTATION=wrong-expectation</c> flips the
/// create-scenario expectation, so the gate must fail and the process must exit nonzero.
/// </summary>
public static class PalOrmNativeGate
{
    public const string TotalSentinel = "CRESTCREATES_PALORM_GENERATED_CRUD_NATIVE_OK";

    public const string MutationVariable = "CREST_PALORM_GATE_MUTATION";

    private const string WrongExpectationMutation = "wrong-expectation";

    private const string TenantA = "tenant-a";
    private const string TenantB = "tenant-b";
    private static readonly Guid UserOne = Guid.Parse("11111111-1111-1111-1111-111111111111");

    public static string NewSchemaName() => "palormgate_" + Guid.NewGuid().ToString("N");

    public static void PrepareSchema(string baseConnectionString, string schema)
    {
        using var connection = new NpgsqlConnection(baseConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = SchemaSql(schema);
        command.ExecuteNonQuery();
    }

    public static async Task<int> RunAsync(WebApplication app, string baseConnectionString, string schema)
    {
        var mutation = Environment.GetEnvironmentVariable(MutationVariable) ?? string.Empty;
        var failures = new List<string>();

        await app.StartAsync().ConfigureAwait(false);
        try
        {
            Console.WriteLine($"palorm-gate schema: {schema}");
            var context = new GateContext(app.Services, mutation);

            foreach (var (name, run) in Scenarios())
            {
                try
                {
                    await run(context).ConfigureAwait(false);
                    Console.WriteLine($"{name}:PASS");
                }
                catch (Exception exception)
                {
                    failures.Add($"{name}: {exception.GetType().Name}: {exception.Message}");
                    Console.WriteLine($"{name}:FAIL {exception.GetType().Name}: {exception.Message}");
                }
            }
        }
        finally
        {
            await app.StopAsync().ConfigureAwait(false);
            DropSchema(baseConnectionString, schema);
        }

        if (failures.Count == 0)
        {
            Console.WriteLine(TotalSentinel);
            return 0;
        }

        Console.Error.WriteLine("palorm-gate failures: " + string.Join(" | ", failures));
        return 1;
    }

    private static IEnumerable<(string Name, Func<GateContext, Task> Run)> Scenarios()
    {
        yield return ("dual-feature-activation", DualFeatureActivationAsync);
        yield return ("create", CreateAsync);
        yield return ("get-by-id", GetByIdAsync);
        yield return ("search-filter-sort-page", SearchFilterSortPageAsync);
        yield return ("search-default-sort", SearchDefaultSortAsync);
        yield return ("update-with-stamp", UpdateWithStampAsync);
        yield return ("stale-stamp-rejected", StaleStampRejectedAsync);
        yield return ("delete-with-stamp", DeleteWithStampAsync);
        yield return ("post-delete-get-not-found", PostDeleteGetNotFoundAsync);
        yield return ("tenant-isolation", TenantIsolationAsync);
        yield return ("second-feature-typed-seam", SecondFeatureTypedSeamAsync);
    }

    private static Task DualFeatureActivationAsync(GateContext context)
    {
        var services = context.Services;
        using var scope = services.CreateScope();

        var itemService = scope.ServiceProvider.GetRequiredService<PalItemAppService>();
        Check(ReferenceEquals(itemService, scope.ServiceProvider.GetRequiredService<IPalItemAppService>()),
            "the concrete and interface service registrations must resolve to one scoped instance");
        var tagService = scope.ServiceProvider.GetRequiredService<PalTagAppService>();
        Check(tagService is not null, "the second Feature's service must resolve");

        // The capability runtime contributes its own legacy module; each generated Feature adds one.
        Check(services.GetServices<ICapabilityHandlerModule>().Count() == 3,
            "the runtime plus both generated Features must contribute one handler module each");
        Check(services.GetServices<CapabilityEndpointContribution>().Count() == 2,
            "each generated Feature must contribute exactly one endpoint contribution");
        Check(services.GetServices<IPermissionDefinitionProvider>().Count() == 2,
            "each generated Feature must contribute exactly one permission provider");
        Check(services.GetServices<IConfigureOptions<JsonOptions>>().Count() == 2,
            "each generated Feature must contribute exactly one JSON options configurator");

        var options = services.GetRequiredService<IOptions<JsonOptions>>().Value;
        var contextAssemblies = options.SerializerOptions.TypeInfoResolverChain
            .Where(resolver => resolver.GetType().Name == "CrestCreatesCrudJsonSerializerContext")
            .Select(resolver => resolver.GetType().Assembly.GetName().Name)
            .ToList();
        Check(contextAssemblies.Count == 2, "both generated CRUD JSON contexts must be chained");
        Check(contextAssemblies.Contains("CrestCreates.GeneratedCrud.PalOrmFixture.Feature"),
            "the Feature JSON context must be present");
        Check(contextAssemblies.Contains("CrestCreates.GeneratedCrud.PalOrmFixture.SecondFeature"),
            "the SecondFeature JSON context must be present");
        return Task.CompletedTask;
    }

    private static async Task CreateAsync(GateContext context)
    {
        context.CreatedName = "gate-item-" + Guid.NewGuid().ToString("N")[..8];
        var created = await RunInScopeAsync(context, serviceProvider =>
            serviceProvider.GetRequiredService<PalItemAppService>().CreateAsync(new CreatePalItemDto
            {
                Name = context.CreatedName,
                Description = "gate row",
                Price = 12.5m,
                Stock = 9,
                IsActive = true,
                Status = PalItemStatus.Active
            }));

        // P4 S6 fix under NativeAOT: the repository mints the empty Guid primary key through the
        // IEntityIdSetter seam, exactly like EF's client-side Guid value generator.
        Check(created.Id != Guid.Empty, "the persisted identity must be minted before insert");
        Check(created.TenantId == TenantA, $"the tenant stamp must come from the current tenant, got '{created.TenantId}'");
        Check(created.CreatorId == UserOne, "the creator audit must record the current user");
        Check(created.ConcurrencyStamp == string.Empty,
            "an inserted row starts with the empty stamp until the first update rotates it");

        var expectedName = context.Mutation == WrongExpectationMutation
            ? context.CreatedName + "-WRONG"
            : context.CreatedName;
        Check(created.Name == expectedName, $"the created name must round-trip (expected '{expectedName}')");

        context.CreatedId = created.Id;
        context.CreatedStamp = created.ConcurrencyStamp;
    }

    private static async Task GetByIdAsync(GateContext context)
    {
        // No ambient unit of work here: the generated PalORM read carries its own [UnitOfWorkMo]
        // frame, so a missing weave would surface as the repository's no-session refusal.
        var fetched = await RunInScopeAsync(context, serviceProvider =>
            serviceProvider.GetRequiredService<PalItemAppService>().GetByIdAsync(context.CreatedId));
        Check(fetched is not null, "the created row must be readable through the typed seam");
        Check(fetched!.Name == context.CreatedName, "the read must return the created row");
    }

    private static async Task SearchFilterSortPageAsync(GateContext context)
    {
        var prefix = "gate-search-" + Guid.NewGuid().ToString("N")[..8];
        foreach (var price in new[] { 1.5m, 2.5m, 3.5m })
        {
            var name = prefix + "-" + price.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var arrangement = await RunInScopeAsync(context, serviceProvider =>
                serviceProvider.GetRequiredService<PalItemAppService>().CreateAsync(new CreatePalItemDto
                {
                    Name = name,
                    Price = price,
                    Stock = 1,
                    IsActive = true,
                    Status = PalItemStatus.Draft
                }));
            Check(arrangement.Id != Guid.Empty, "arrangement rows must be minted too");
        }

        var page = await RunInReadScopeAsync(context, serviceProvider =>
            serviceProvider.GetRequiredService<PalItemAppService>().GetListAsync(new PalItemListRequestDto
            {
                PageIndex = 0,
                PageSize = 2,
                Filters = [new FilterDescriptor("Name", FilterOperator.Contains, JsonString(prefix))],
                Sorts = [new SortDescriptor("Price", SortDirection.Descending)]
            }));

        Check(page.TotalCount == 3, $"the unique prefix filter must match the three arranged rows, got {page.TotalCount}");
        Check(page.Items.Count == 2, "the bounded page must carry exactly pageSize rows");
        Check(page.Items[0].Price == 3.5m, "the explicit Price-desc sort must rank first");
        Check(page.Items[1].Price == 2.5m, "the explicit Price-desc sort must rank second");
    }

    private static async Task SearchDefaultSortAsync(GateContext context)
    {
        var prefix = "gate-default-" + Guid.NewGuid().ToString("N")[..8];
        foreach (var index in Enumerable.Range(0, 3))
        {
            var name = prefix + "-" + index.ToString(System.Globalization.CultureInfo.InvariantCulture);
            await RunInScopeAsync(context, serviceProvider =>
                serviceProvider.GetRequiredService<PalItemAppService>().CreateAsync(new CreatePalItemDto
                {
                    Name = name,
                    Price = 7.5m,
                    Stock = 1,
                    IsActive = false,
                    Status = PalItemStatus.Retired
                }));
        }

        var page = await RunInReadScopeAsync(context, serviceProvider =>
            serviceProvider.GetRequiredService<PalItemAppService>().GetListAsync(new PalItemListRequestDto
            {
                PageIndex = 0,
                PageSize = 10,
                Filters = [new FilterDescriptor("Name", FilterOperator.Contains, JsonString(prefix))]
            }));

        Check(page.TotalCount == 3, "the default-order search must return the three arranged rows");
        var expected = page.Items
            .OrderByDescending(item => item.CreationTime)
            .ThenByDescending(item => item.Id)
            .Select(item => item.Id)
            .ToList();
        Check(page.Items.Select(item => item.Id).SequenceEqual(expected),
            "the default ordering must be CreationTime desc with the Id desc tiebreak");
    }

    private static async Task UpdateWithStampAsync(GateContext context)
    {
        context.UpdatedName = "gate-updated-" + Guid.NewGuid().ToString("N")[..8];
        var updated = await RunInScopeAsync(context, serviceProvider =>
            serviceProvider.GetRequiredService<PalItemAppService>().UpdateAsync(context.CreatedId, new UpdatePalItemDto
            {
                Name = context.UpdatedName,
                Description = null,
                Price = 99.75m,
                Stock = 3,
                IsActive = false,
                OwnerId = null,
                Status = PalItemStatus.Active,
                ConcurrencyStamp = context.CreatedStamp
            }));

        Check(updated.Name == context.UpdatedName, "the update must be applied");
        Check(!string.IsNullOrWhiteSpace(updated.ConcurrencyStamp), "a successful update must rotate the stamp");
        Check(updated.ConcurrencyStamp != context.CreatedStamp, "the rotated stamp must differ from the submitted one");
        Check(updated.LastModificationTime is not null, "the modification audit must be stamped");
        context.StampAfterUpdate = updated.ConcurrencyStamp;
    }

    private static async Task StaleStampRejectedAsync(GateContext context)
    {
        try
        {
            await RunInScopeAsync(context, serviceProvider =>
                serviceProvider.GetRequiredService<PalItemAppService>().UpdateAsync(context.CreatedId, new UpdatePalItemDto
                {
                    Name = context.CreatedName + "-stale",
                    Price = 1m,
                    Stock = 1,
                    IsActive = false,
                    Status = PalItemStatus.Retired,
                    ConcurrencyStamp = context.CreatedStamp
                }));
            throw new InvalidOperationException("a stale stamp must be rejected instead of applied");
        }
        catch (CrestConcurrencyException)
        {
            // Expected: the conditional write loses at the repository seam.
        }

        var stored = await RunInReadScopeAsync(context, serviceProvider =>
            serviceProvider.GetRequiredService<PalItemAppService>().GetByIdAsync(context.CreatedId));
        Check(stored is not null && stored.Name == context.UpdatedName,
            "the rejected update must keep exactly the state the committed update left");
    }

    private static async Task DeleteWithStampAsync(GateContext context)
    {
        await RunInScopeAsync(context, async serviceProvider =>
        {
            await serviceProvider.GetRequiredService<PalItemAppService>()
                .DeleteAsync(context.CreatedId, context.StampAfterUpdate);
            return true;
        });

        var hidden = false;
        try
        {
            await RunInReadScopeAsync(context, serviceProvider =>
                serviceProvider.GetRequiredService<PalItemAppService>().GetByIdAsync(context.CreatedId));
        }
        catch (CrestEntityNotFoundException)
        {
            hidden = true;
        }

        Check(hidden, "the stamped delete must hide the row from the enforced live predicate");
    }

    private static async Task PostDeleteGetNotFoundAsync(GateContext context)
    {
        try
        {
            await RunInReadScopeAsync(context, serviceProvider =>
                serviceProvider.GetRequiredService<PalItemAppService>().GetByIdAsync(context.CreatedId));
            throw new InvalidOperationException("the soft-deleted row must not be readable");
        }
        catch (CrestEntityNotFoundException)
        {
            // Expected: the enforced live predicate hides the row.
        }

        var page = await RunInReadScopeAsync(context, serviceProvider =>
            serviceProvider.GetRequiredService<PalItemAppService>().GetListAsync(new PalItemListRequestDto
            {
                PageIndex = 0,
                PageSize = 10,
                Filters = [new FilterDescriptor("Name", FilterOperator.Equals, JsonString(context.UpdatedName))]
            }));
        Check(page.TotalCount == 0, "the soft-deleted row must not appear in the bounded search");
    }

    private static async Task TenantIsolationAsync(GateContext context)
    {
        context.UseTenant(context.Services, TenantB, UserOne);
        try
        {
            var foreignName = "gate-foreign-" + Guid.NewGuid().ToString("N")[..8];
            var foreign = await RunInScopeAsync(context, serviceProvider =>
                serviceProvider.GetRequiredService<PalItemAppService>().CreateAsync(new CreatePalItemDto
                {
                    Name = foreignName,
                    Price = 5.5m,
                    Stock = 1,
                    IsActive = true,
                    Status = PalItemStatus.Draft
                }));
            Check(foreign.TenantId == TenantB, "the foreign row must carry the switched tenant");

            context.UseTenant(context.Services, TenantA, UserOne);
            try
            {
                await RunInReadScopeAsync(context, serviceProvider =>
                    serviceProvider.GetRequiredService<PalItemAppService>().GetByIdAsync(foreign.Id));
                throw new InvalidOperationException("a cross-tenant id must answer as not-found");
            }
            catch (CrestEntityNotFoundException)
            {
                // Expected: the tenant gate hides the row.
            }

            var page = await RunInReadScopeAsync(context, serviceProvider =>
                serviceProvider.GetRequiredService<PalItemAppService>().GetListAsync(new PalItemListRequestDto
                {
                    PageIndex = 0,
                    PageSize = 10,
                    Filters = [new FilterDescriptor("Name", FilterOperator.Equals, JsonString(foreignName))]
                }));
            Check(page.TotalCount == 0, "the foreign tenant's row must not appear in the bounded search");
        }
        finally
        {
            context.UseTenant(context.Services, TenantA, UserOne);
        }
    }

    private static async Task SecondFeatureTypedSeamAsync(GateContext context)
    {
        // The second Feature is deliberately not woven (the S6 fixture comment documents that its
        // acceptance covers activation + JSON closure, not the UnitOfWork write leg). Its typed read
        // seam still executes real SQL against the provisioned tag table in the native process.
        var page = await RunInReadScopeAsync(context, serviceProvider =>
            serviceProvider.GetRequiredService<PalTagAppService>().GetListAsync(new PalTagListRequestDto
            {
                PageIndex = 0,
                PageSize = 10,
                Filters = [new FilterDescriptor("Name", FilterOperator.Equals, JsonString("gate-tag-absent"))]
            }));
        Check(page.TotalCount == 0, "the second Feature's typed search must execute and match no rows");

        try
        {
            await RunInReadScopeAsync(context, serviceProvider =>
                serviceProvider.GetRequiredService<PalTagAppService>().GetByIdAsync(Guid.NewGuid()));
            throw new InvalidOperationException("an unknown tag id must answer as not-found");
        }
        catch (CrestEntityNotFoundException)
        {
            // Expected: the second Feature's typed seam answers the missing-row contract.
        }
    }

    private static async Task<T> RunInScopeAsync<T>(GateContext context, Func<IServiceProvider, Task<T>> body)
    {
        await using var scope = context.Services.CreateAsyncScope();
        return await body(scope.ServiceProvider).ConfigureAwait(false);
    }

    private static async Task<T> RunInReadScopeAsync<T>(GateContext context, Func<IServiceProvider, Task<T>> body)
    {
        await using var scope = context.Services.CreateAsyncScope();
        var manager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
        var unitOfWorkScope = manager.BeginScope();
        await unitOfWorkScope.StartAsync().ConfigureAwait(false);
        try
        {
            var result = await body(scope.ServiceProvider).ConfigureAwait(false);
            await unitOfWorkScope.CompleteAsync().ConfigureAwait(false);
            return result;
        }
        finally
        {
            await unitOfWorkScope.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static JsonElement JsonString(string value)
        // The gate's values are generated identifiers; a minimal escape keeps the JSON literal
        // valid without touching reflection-based serialization (disabled in this host).
        => JsonDocument.Parse("\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"").RootElement;

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private static void DropSchema(string baseConnectionString, string schema)
    {
        try
        {
            using var connection = new NpgsqlConnection(baseConnectionString);
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"DROP SCHEMA IF EXISTS \"{schema}\" CASCADE";
            command.ExecuteNonQuery();
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"palorm-gate schema cleanup failed: {exception.GetType().Name}: {exception.Message}");
        }
    }

    private static string SchemaSql(string schema) => $$"""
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

    private sealed class GateContext(IServiceProvider services, string mutation)
    {
        public IServiceProvider Services { get; } = services;

        public string Mutation { get; } = mutation;

        public Guid CreatedId { get; set; }

        public string CreatedName { get; set; } = string.Empty;

        public string CreatedStamp { get; set; } = string.Empty;

        public string UpdatedName { get; set; } = string.Empty;

        public string StampAfterUpdate { get; set; } = string.Empty;

        public void UseTenant(IServiceProvider services, string tenantId, Guid userId)
        {
            services.GetRequiredService<PalOrmFixtureCurrentTenant>().Id = tenantId;
            var user = services.GetRequiredService<PalOrmFixtureCurrentUser>();
            user.Id = userId.ToString();
            user.UserName = $"user-{userId:N}";
            user.TenantId = tenantId;
            user.DataScopeValue = (int)DataScope.Tenant;
        }
    }
}
