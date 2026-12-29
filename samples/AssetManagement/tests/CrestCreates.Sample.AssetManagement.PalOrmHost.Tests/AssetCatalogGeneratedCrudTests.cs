using System.Net;
using System.Text;
using System.Text.Json;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.Core.Abstractions.Identity;
using CrestCreates.Domain.Shared.Permissions;
using CrestCreates.Sample.AssetManagement.Catalog.Feature.Entries.Permissions;
using CrestCreates.Sample.AssetManagement.Host;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace CrestCreates.Sample.AssetManagement.PalOrmHost.Tests;

/// <summary>
/// P5 S2 acceptance: the generated CRUD track over the real Asset host in palorm mode — real HTTP →
/// capability pipeline → authorization/tenant → PalORM unit of work → typed query/repository →
/// PostgreSQL. The host starts with reflection-based JSON disabled, so a successful round trip also
/// proves the generated JSON-root closure on the final options.
/// </summary>
[Collection("palorm-host")]
public sealed class AssetCatalogGeneratedCrudTests : IAsyncLifetime
{
    private const string TenantA = "tenant-a";
    private const string TenantB = "tenant-b";
    private const string UserHeader = "X-Asset-User";
    private const string TenantHeader = "X-Asset-Tenant";
    private const string RolesHeader = "X-Asset-Roles";
    private const string DataScopeHeader = "X-Asset-Data-Scope";

    private readonly AssetPalOrmHostFactory _factory = new();
    private HttpClient _manager = null!;

    public async Task InitializeAsync()
    {
        await _factory.PrepareBusinessSchemaAsync();
        _manager = CreateClient(TenantA, "p5-manager", AssetPermissionRoleResolver.AssetManagerName);
        await GrantCatalogPermissionsAsync();
    }

    public async Task DisposeAsync()
    {
        _manager.Dispose();
        await _factory.DisposeAsync();
        await _factory.DropSchemasAsync();
    }

    [Fact]
    public async Task Generated_endpoints_persist_single_and_list_reads_through_the_palorm_schema()
    {
        var createResponse = await _manager.PostAsync(
            "/api/asset-catalog-entries",
            JsonContent("""{"code":"P5-CAT-0001","name":"Drill bits","description":"reference data","sortOrder":1,"isActive":true}"""));
        createResponse.StatusCode.Should().Be(HttpStatusCode.OK,
            "the generated create endpoint must be mapped on the Asset host capability pipeline");
        using var created = await ReadDocumentAsync(createResponse);
        created.RootElement.GetProperty("code").GetInt32().Should().Be(200);
        var data = created.RootElement.GetProperty("data");
        var id = data.GetProperty("id").GetGuid();
        id.Should().NotBeEmpty("the PalORM repository must mint the identity for an empty Guid key");
        data.GetProperty("tenantId").GetString().Should().Be(TenantA);
        data.GetProperty("code").GetString().Should().Be("P5-CAT-0001");
        data.GetProperty("concurrencyStamp").GetString().Should().NotBeNullOrEmpty();

        var getResponse = await _manager.GetAsync($"/api/asset-catalog-entries/{id}");
        getResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        using var loaded = await ReadDocumentAsync(getResponse);
        var loadedData = loaded.RootElement.GetProperty("data");
        loadedData.GetProperty("id").GetGuid().Should().Be(id);
        loadedData.GetProperty("name").GetString().Should().Be("Drill bits");
        loadedData.GetProperty("sortOrder").GetInt32().Should().Be(1);

        var searchResponse = await _manager.PostAsync(
            "/api/asset-catalog-entries/search",
            JsonContent("""{"pageIndex":0,"pageSize":10,"filters":[{"field":"Code","operator":2,"value":"P5-CAT-0001"}]}"""));
        searchResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        using var searched = await ReadDocumentAsync(searchResponse);
        var page = searched.RootElement.GetProperty("data");
        page.GetProperty("totalCount").GetInt32().Should().Be(1,
            "the typed PalORM query adapter must apply the filter inside the visible tenant");
        page.GetProperty("pageIndex").GetInt32().Should().Be(0);

        ScalarAsync(
            "SELECT COUNT(*) FROM asset_catalog_entries WHERE id = @id AND tenant_id = @tenant",
            ("id", id), ("tenant", TenantA)).Should().Be(1,
            "the row must live in the versioned business schema");
    }

    [Fact]
    public async Task Failure_bodies_stay_serializable_through_the_generated_json_roots()
    {
        var response = await _manager.PostAsync(
            "/api/asset-catalog-entries/search",
            JsonContent("""{"pageIndex":0,"pageSize":10,"filters":[{"field":"NoSuchField","operator":2,"value":"x"}]}"""));

        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError,
            "an unsupported typed filter is rejected before the query executes");
        using var body = await ReadDocumentAsync(response);
        body.RootElement.GetProperty("errorCode").GetString().Should().Be("Crest.InternalError",
            "the failure DTO must serialize from the generated context with reflection disabled");
        (await response.Content.ReadAsStringAsync()).Should().NotContain("NoSuchField",
            "an unclassified rejection must not expose its raw message");
    }

    [Fact]
    public async Task Requests_without_the_generated_grant_answer_403()
    {
        var unprivileged = CreateClient(TenantA, "p5-user", AssetPermissionRoleResolver.AssetUserName);
        try
        {
            var response = await unprivileged.GetAsync($"/api/asset-catalog-entries/{Guid.NewGuid()}");
            response.StatusCode.Should().Be(HttpStatusCode.Forbidden,
                "the generated permission check must deny a mapped role without the catalog grant");
        }
        finally
        {
            unprivileged.Dispose();
        }
    }

    [Fact]
    public async Task Generated_reads_stay_tenant_scoped_on_the_business_schema()
    {
        var createResponse = await _manager.PostAsync(
            "/api/asset-catalog-entries",
            JsonContent("""{"code":"P5-ISO-0001","name":"Tenant A only","sortOrder":2,"isActive":true}"""));
        createResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        using var created = await ReadDocumentAsync(createResponse);
        var id = created.RootElement.GetProperty("data").GetProperty("id").GetGuid();

        var foreign = CreateClient(TenantB, "p5-manager-b", AssetPermissionRoleResolver.AssetManagerName);
        try
        {
            var searchResponse = await foreign.PostAsync(
                "/api/asset-catalog-entries/search",
                JsonContent("""{"pageIndex":0,"pageSize":10,"filters":[{"field":"Code","operator":2,"value":"P5-ISO-0001"}]}"""));
            searchResponse.StatusCode.Should().Be(HttpStatusCode.OK);
            using var searched = await ReadDocumentAsync(searchResponse);
            searched.RootElement.GetProperty("data").GetProperty("totalCount").GetInt32().Should().Be(0,
                "the PalORM enforced tenant predicate must hide the foreign tenant's rows");

            var getResponse = await foreign.GetAsync($"/api/asset-catalog-entries/{id}");
            getResponse.StatusCode.Should().Be(HttpStatusCode.NotFound,
                "a row outside the visible tenant must answer the generated 404 envelope");
        }
        finally
        {
            foreign.Dispose();
        }
    }

    private HttpClient CreateClient(string tenantId, string userId, string role)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add(UserHeader, userId);
        client.DefaultRequestHeaders.Add(TenantHeader, tenantId);
        client.DefaultRequestHeaders.Add(RolesHeader, role);
        client.DefaultRequestHeaders.Add(DataScopeHeader, "Tenant");
        return client;
    }

    private async Task GrantCatalogPermissionsAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<IPermissionGrantManager>();
        var permissions = new[]
        {
            AssetCatalogEntryCrudPermissions.Create,
            AssetCatalogEntryCrudPermissions.Get,
            AssetCatalogEntryCrudPermissions.Search,
            AssetCatalogEntryCrudPermissions.Update,
            AssetCatalogEntryCrudPermissions.Delete
        };
        foreach (var permission in permissions)
        {
            await manager.GrantAsync(new PermissionGrantInfo
            {
                PermissionName = permission,
                Subject = SubjectRef.ForRole(AssetPermissionRoleResolver.AssetManagerRole),
                Scope = PermissionGrantScope.Global
            });
        }
    }

    private long ScalarAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        using var connection = new NpgsqlConnection(_factory.BusinessConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return Convert.ToInt64(command.ExecuteScalar());
    }

    private static StringContent JsonContent(string json)
        => new(json, Encoding.UTF8, "application/json");

    private static async Task<JsonDocument> ReadDocumentAsync(HttpResponseMessage response)
        => JsonDocument.Parse(await response.Content.ReadAsStringAsync());
}
