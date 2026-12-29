using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using CrestCreates.Authorization;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.Core.Abstractions.Identity;
using CrestCreates.Domain.Shared.Enums;
using CrestCreates.Domain.Shared.Permissions;
using CrestCreates.Sample.AssetManagement.Catalog.Feature.Entries.Permissions;
using CrestCreates.Runtime.Persistence.PostgreSql;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace CrestCreates.Sample.AssetManagement.Host;

/// <summary>
/// P5 D7 golden profile: 在既有 golden 场景外壳内运行 palorm 三轨——轨 2 复用既有金链断言
/// （Asset 领域写路径经 PalOrm store 透明持久化），轨 1 驱动生成 CRUD 端点全矩阵，
/// 轨 3 验证同请求 Outbox 提交/回滚两行一致；全部通过后打印 palorm 总 sentinel。
/// 任一轨失败即返回非零（P5 不宣称 G5 闭环）。
/// </summary>
public static class AssetPalormGoldenScenario
{
    public const string Sentinel = "CRESTCREATES_ASSET_PALORM_GOLDEN_OK";

    private const string TenantA = "golden-tenant";
    private const string TenantB = "golden-tenant-b";
    private const string TenantHeader = "X-Asset-Tenant";
    private const string RolesHeader = "X-Asset-Roles";
    private const string UserIdHeader = "X-Asset-User";

    public static async Task<int> RunAsync(WebApplication app)
    {
        try
        {
            // 轨 2：既有金链断言重跑（palorm 模式下 IAssetStore 已是 PalOrm 持久化）。
            var goldenExit = await AssetGoldenScenario.RunAsync(app);
            if (goldenExit != 0)
            {
                return goldenExit;
            }

            var crudExit = await RunGeneratedCrudTrackAsync(app);
            if (crudExit != 0)
            {
                return crudExit;
            }

            var outboxExit = await RunOutboxTrackAsync(app);
            if (outboxExit != 0)
            {
                return outboxExit;
            }

            Console.WriteLine(Sentinel);
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception);
            return 1;
        }
    }

    private static async Task<int> RunGeneratedCrudTrackAsync(WebApplication app)
    {
        await GrantCatalogPermissionsAsync(app);
        var code = $"P5-GOLD-{Guid.NewGuid():N}";
        using var manager = CreateClient(app, TenantA, "golden-agent-manager", AssetPermissionRoleResolver.AssetManagerName);

        var createResponse = await manager.PostAsync(
            "/api/asset-catalog-entries",
            JsonContent($$"""{"code":"{{code}}","name":"golden catalog","description":"p5","sortOrder":1,"isActive":true}"""));
        if (createResponse.StatusCode != HttpStatusCode.OK)
        {
            return 40;
        }

        using var created = await ReadDocumentAsync(createResponse);
        var createdData = created.RootElement.GetProperty("data");
        var id = createdData.GetProperty("id").GetGuid();
        var stamp = createdData.GetProperty("concurrencyStamp").GetString();
        if (createdData.GetProperty("tenantId").GetString() != TenantA || string.IsNullOrEmpty(stamp))
        {
            return 41;
        }

        var getResponse = await manager.GetAsync($"/api/asset-catalog-entries/{id}");
        if (getResponse.StatusCode != HttpStatusCode.OK)
        {
            return 42;
        }

        using (var loaded = await ReadDocumentAsync(getResponse))
        {
            if (loaded.RootElement.GetProperty("data").GetProperty("code").GetString() != code)
            {
                return 42;
            }
        }

        var searchResponse = await manager.PostAsync(
            "/api/asset-catalog-entries/search",
            JsonContent($$"""{"pageIndex":0,"pageSize":10,"filters":[{"field":"Code","operator":2,"value":"{{code}}"}]}"""));
        using (var searched = await ReadDocumentAsync(searchResponse))
        {
            if (searchResponse.StatusCode != HttpStatusCode.OK
                || searched.RootElement.GetProperty("data").GetProperty("totalCount").GetInt32() != 1)
            {
                return 43;
            }
        }

        var updateResponse = await manager.PutAsync(
            $"/api/asset-catalog-entries/{id}",
            JsonContent($$"""{"code":"{{code}}","name":"golden catalog v2","description":null,"sortOrder":2,"isActive":true,"concurrencyStamp":"{{stamp}}"}"""));
        if (updateResponse.StatusCode != HttpStatusCode.OK)
        {
            return 44;
        }

        var staleResponse = await manager.PutAsync(
            $"/api/asset-catalog-entries/{id}",
            JsonContent($$"""{"code":"{{code}}","name":"stale overwrite","description":null,"sortOrder":3,"isActive":true,"concurrencyStamp":"{{stamp}}"}"""));
        if (staleResponse.StatusCode == HttpStatusCode.OK)
        {
            return 45;
        }

        var afterStale = await manager.GetAsync($"/api/asset-catalog-entries/{id}");
        string? deleteStamp;
        using (var current = await ReadDocumentAsync(afterStale))
        {
            var data = current.RootElement.GetProperty("data");
            if (data.GetProperty("name").GetString() != "golden catalog v2")
            {
                return 45;
            }

            deleteStamp = data.GetProperty("concurrencyStamp").GetString();
        }

        using var deleteRequest = new HttpRequestMessage(HttpMethod.Delete, $"/api/asset-catalog-entries/{id}");
        deleteRequest.Headers.TryAddWithoutValidation("If-Match", deleteStamp);
        using var deleteResponse = await manager.SendAsync(deleteRequest);
        if (deleteResponse.StatusCode != HttpStatusCode.OK)
        {
            return 46;
        }

        var afterDelete = await manager.GetAsync($"/api/asset-catalog-entries/{id}");
        if (afterDelete.StatusCode != HttpStatusCode.NotFound)
        {
            return 47;
        }

        using (var foreign = CreateClient(app, TenantB, "golden-tenant-b-manager", AssetPermissionRoleResolver.AssetManagerName))
        {
            var foreignSearch = await foreign.PostAsync(
                "/api/asset-catalog-entries/search",
                JsonContent($$"""{"pageIndex":0,"pageSize":10,"filters":[{"field":"Code","operator":2,"value":"{{code}}"}]}"""));
            using var foreignPage = await ReadDocumentAsync(foreignSearch);
            if (foreignSearch.StatusCode != HttpStatusCode.OK
                || foreignPage.RootElement.GetProperty("data").GetProperty("totalCount").GetInt32() != 0)
            {
                return 48;
            }
        }

        using (var unprivileged = CreateClient(app, TenantA, "golden-agent-user", AssetPermissionRoleResolver.AssetUserName))
        {
            var forbidden = await unprivileged.GetAsync($"/api/asset-catalog-entries/{Guid.NewGuid()}");
            if (forbidden.StatusCode != HttpStatusCode.Forbidden)
            {
                return 49;
            }
        }

        return 0;
    }

    private static async Task<int> RunOutboxTrackAsync(WebApplication app)
    {
        using var scope = app.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<AssetExecutionIdentity>().Set(
            TenantA, "golden-agent-manager", dataScope: DataScope.Tenant);
        var recorder = scope.ServiceProvider.GetRequiredService<AssetRecordChangeRecorder>();

        var committedCode = $"P5-GOLD-OUT-{Guid.NewGuid():N}";
        var committed = await recorder.RecordAsync(committedCode, "golden outbox commit", crashSeam: null);
        if (!await WaitForEffectAsync(app, committed.MessageId, expected: 1, timeoutSeconds: 20))
        {
            return 31;
        }

        if (await CountBusinessAsync(scope, committedCode) != 1)
        {
            return 32;
        }

        var rolledBackCode = $"P5-GOLD-RB-{Guid.NewGuid():N}";
        var rolledBack = await recorder.RecordAndRollbackAsync(rolledBackCode, "golden outbox rollback");
        if (await CountBusinessAsync(scope, rolledBackCode) != 0)
        {
            return 33;
        }

        if (await CountOutboxAsync(scope, rolledBack.MessageId) != 0)
        {
            return 34;
        }

        if (await CountEffectAsync(scope, rolledBack.MessageId) != 0)
        {
            return 35;
        }

        return 0;
    }

    private static async Task GrantCatalogPermissionsAsync(WebApplication app)
    {
        using var scope = app.Services.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<IPermissionGrantManager>();
        foreach (var permission in new[]
                 {
                     AssetCatalogEntryCrudPermissions.Create,
                     AssetCatalogEntryCrudPermissions.Get,
                     AssetCatalogEntryCrudPermissions.Search,
                     AssetCatalogEntryCrudPermissions.Update,
                     AssetCatalogEntryCrudPermissions.Delete
                 })
        {
            await manager.GrantAsync(new PermissionGrantInfo
            {
                PermissionName = permission,
                Subject = SubjectRef.ForRole(AssetPermissionRoleResolver.AssetManagerRole),
                Scope = PermissionGrantScope.Global
            });
        }
    }

    private static HttpClient CreateClient(WebApplication app, string tenant, string user, string role)
    {
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()?.Addresses.SingleOrDefault()
            ?? throw new InvalidOperationException("The palorm golden server address is unavailable.");
        var client = new HttpClient { BaseAddress = new Uri(address) };
        client.DefaultRequestHeaders.Add(TenantHeader, tenant);
        client.DefaultRequestHeaders.Add(UserIdHeader, user);
        client.DefaultRequestHeaders.Add(RolesHeader, role);
        client.DefaultRequestHeaders.Add(AssetExecutionIdentity.DataScopeHeader, "Tenant");
        return client;
    }

    private static async Task<bool> WaitForEffectAsync(WebApplication app, string messageId, int expected, int timeoutSeconds)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(timeoutSeconds);
        while (DateTimeOffset.UtcNow < deadline)
        {
            using (var scope = app.Services.CreateScope())
            {
                if (await CountEffectAsync(scope, messageId) == expected)
                {
                    return true;
                }
            }

            await Task.Delay(100);
        }

        return false;
    }

    private static async Task<long> CountBusinessAsync(IServiceScope scope, string code)
    {
        await using var connection = new NpgsqlConnection(BusinessConnectionString(scope));
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "select count(*) from asset_catalog_entries where code = @code";
        command.Parameters.AddWithValue("code", code);
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }

    private static async Task<long> CountEffectAsync(IServiceScope scope, string messageId)
    {
        await using var connection = new NpgsqlConnection(BusinessConnectionString(scope));
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "select count(*) from asset_record_change_effects where message_id = @id";
        command.Parameters.AddWithValue("id", messageId);
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }

    private static async Task<long> CountOutboxAsync(IServiceScope scope, string messageId)
    {
        // 以 Runtime 持久化选项为准（配置/环境变量回退已在其注册时收敛）。
        var options = scope.ServiceProvider.GetRequiredService<PostgreSqlRuntimePersistenceOptions>();
        var dataSource = scope.ServiceProvider.GetRequiredService<NpgsqlDataSource>();
        await using var command = dataSource.CreateCommand(
            $"select count(*) from \"{options.Schema}\".runtime_outbox_messages where message_id = @id");
        command.Parameters.AddWithValue("id", messageId);
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }

    private static string BusinessConnectionString(IServiceScope scope)
        => scope.ServiceProvider.GetRequiredService<AssetRecordChangeStoreOptions>().ConnectionString;

    private static StringContent JsonContent(string json) => new(json, Encoding.UTF8, "application/json");

    private static async Task<JsonDocument> ReadDocumentAsync(HttpResponseMessage response)
        => JsonDocument.Parse(await response.Content.ReadAsStringAsync());
}
