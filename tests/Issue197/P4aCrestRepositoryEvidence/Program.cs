// #197 P4a Gate G4a-0 Crest 侧证据（可复现夹具，非生产代码、不进 solution/CI/守卫计数）：
// 真实领域聚合 Asset（私有构造 + 私有 setter + Rehydrate 静态工厂）经真实
// PalOrmRepository<Asset, Guid, PostgreSqlProvider> + PalOrmUnitOfWork 完成读写，
// 覆盖：DI 构造、租户 / 审计 / 并发 / 数据权限语义、Rehydrate 不重放历史事件、
// 新 DomainEvents 经真实 UoW 提交后发布、查询与分配基线对照。
//
// 用法（见 README.md）：
//   dotnet build  tests/Issue197/P4aCrestRepositoryEvidence/P4aCrestRepositoryEvidence.csproj \
//     -p:CrestCreatesPalOrmVersionOverride=7.1.0-crest.4-spike.1 \
//     -p:RestoreConfigFile=$PWD/tests/Issue197/P4aCrestRepositoryEvidence/nuget.config
//   CREST_PALORM_TEST_PG_CONNECTION=... dotnet run --project ... （同上属性，--no-build）
// 退出码：0 = 全部断言通过；1 = 任一断言失败。

using System.Diagnostics;
using System.Runtime.CompilerServices;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.Data.Abstractions;
using CrestCreates.Data.PalORM.Extensions;
using CrestCreates.Data.PalORM.Repositories;
using CrestCreates.Data.PalORM.UnitOfWork;
using CrestCreates.Domain.DataFilter;
using CrestCreates.Domain.DomainEvents;
using CrestCreates.Domain.Exceptions;
using CrestCreates.Domain.Shared.Enums;
using CrestCreates.Issue197.P4aCrestRepositoryEvidence;
using CrestCreates.MultiTenancy.Abstract;
using CrestCreates.Sample.AssetManagement.Domain;
using CrestCreates.Sample.AssetManagement.Domain.Entities;
using Microsoft.Extensions.DependencyInjection;
using PalORM;
using PalORM.PostgreSql;

string baseConnection = Environment.GetEnvironmentVariable("CREST_PALORM_TEST_PG_CONNECTION")
    ?? "Host=127.0.0.1;Port=38645;Database=postgres;Username=postgres;Pooling=false";

string schema = $"p4a_crest_{Guid.NewGuid():N}";
string connectionString =
    $"{baseConnection};Search Path={schema};Application Name=p4a-crest-evidence;Pooling=false";

var failures = new List<string>();
var results = new List<string>();
void Check(bool condition, string id, string description)
{
    Console.WriteLine($"[{(condition ? "PASS" : "FAIL")}] {id} {description}");
    results.Add($"{id} {(condition ? "PASS" : "FAIL")} {description}");
    if (!condition)
        failures.Add($"{id} {description}");
}

const string TenantA = "tenant-a";
const string TenantB = "tenant-b";
var actorId = Guid.Parse("3d2f4aec-8a9b-4b7e-9c1d-0f6a8b7c5d4e");
var otherActorId = Guid.Parse("9b1c2d3e-4f50-4a61-8b72-0c1d2e3f4a5b");
var organizationId = Guid.NewGuid();
var otherOrganizationId = Guid.NewGuid();

var publisher = new RecordingDomainEventPublisher();
var tenant = new EvidenceCurrentTenant();
var user = new EvidenceCurrentUser();
var dataFilter = new DataFilterState();

var services = new ServiceCollection();
services.AddSingleton<IDomainEventPublisher>(publisher);
services.AddSingleton<ICurrentTenant>(tenant);
services.AddSingleton<ICurrentUser>(user);
services.AddSingleton(dataFilter);
services.AddUnitOfWork();
services.AddPalOrmUnitOfWork<PostgreSqlProvider>(_ => new DbOptions
{
    ConnectionString = connectionString,
    ConnectionTimeout = TimeSpan.FromSeconds(5),
    CommandTimeout = TimeSpan.FromSeconds(30),
    MaxRetries = 0,
    CircuitBreakerThreshold = 0
});
services.AddScoped(sp => new PalOrmRepository<Asset, Guid, PostgreSqlProvider>(
    sp.GetRequiredService<PalOrmUnitOfWork<PostgreSqlProvider>>(),
    sp.GetRequiredService<ICurrentTenant>(),
    sp.GetRequiredService<ICurrentUser>(),
    currentUserProvider: null,
    sp.GetRequiredService<DataFilterState>()));
services.AddScoped(sp => new PalOrmRepository<BaselineAssetRow, Guid, PostgreSqlProvider>(
    sp.GetRequiredService<PalOrmUnitOfWork<PostgreSqlProvider>>(),
    sp.GetRequiredService<ICurrentTenant>(),
    sp.GetRequiredService<ICurrentUser>(),
    currentUserProvider: null,
    sp.GetRequiredService<DataFilterState>()));

await using ServiceProvider provider = services.BuildServiceProvider();

await using DataSession<PostgreSqlProvider> raw =
    await DataSession<PostgreSqlProvider>.CreateAsync(DbOptions.Testing(connectionString));

try
{
    await ExecuteDdlAsync($"CREATE SCHEMA IF NOT EXISTS \"{schema}\"");
    await raw.MigrateAsync();

    List<string> assetGaps = await raw.ValidateSchemaAsync<Asset>();
    List<string> baselineGaps = await raw.ValidateSchemaAsync<BaselineAssetRow>();
    Check(assetGaps.Count == 0, "E00a", $"外部映射建表后 ValidateSchemaAsync<Asset> 无缺口（actual: [{string.Join(", ", assetGaps)}]）");
    Check(baselineGaps.Count == 0, "E00b", $"基线实体建表后 ValidateSchemaAsync<BaselineAssetRow> 无缺口（actual: [{string.Join(", ", baselineGaps)}]）");

    long domainColumns = await RawLongAsync($"SELECT COUNT(*) FROM information_schema.columns WHERE table_name = 'p4a_crest_assets' AND column_name ILIKE '%domain%'");
    Check(domainColumns == 0, "E00c", "Asset 表无 DomainEvents 列（事件存储不入映射）");

    // E01：RMC 必要性——真实聚合没有公共无参构造，crest.3 的 new() 约束无法编译。
    Check(typeof(Asset).GetConstructor(Type.EmptyTypes) is null, "E01",
        "真实聚合 Asset 无公共无参构造（new() 约束放松是领域实体直映的编译前提）");

    // E02：DI 构造真实仓储。
    using (var scope = provider.CreateScope())
    {
        var repository = scope.ServiceProvider.GetRequiredService<PalOrmRepository<Asset, Guid, PostgreSqlProvider>>();
        Check(repository is not null, "E02", "PalOrmRepository<Asset, Guid, PostgreSqlProvider> 经 DI 解析成功");

        // E03：无活动 UoW 时确定性拒绝（无自治会话回退）。
        bool rejected = false;
        try
        {
            await repository!.GetListAsync();
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("PORM-I02", StringComparison.Ordinal))
        {
            rejected = true;
        }

        Check(rejected, "E03", "无活动 UoW 时仓储确定性拒绝（PORM-I02，无自治会话回退）");
    }

    // 读路径租户门取 ICurrentTenant.Id（实例非空即启用），写路径审计盖戳取 ICurrentUser.Id：
    // 两者必须在首个读写前建立，否则谓词退化为 tenant_id IS NULL、审计被盖成 null。
    tenant.SetTenantId(TenantA);
    user.SetTenantMember(actorId);

    // E04–E06：写读主链路 + 审计 + 事件。
    var assetId = Guid.NewGuid();
    Asset? created = null;
    string? createdStamp = null;
    int publishedBeforeInsert = publisher.Events.Count;
    var sentinelCreationTime = new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    var sentinelModificationTime = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    await WithWorkAsync(async scope =>
    {
        var repository = scope.ServiceProvider.GetRequiredService<PalOrmRepository<Asset, Guid, PostgreSqlProvider>>();
        // 经 Rehydrate 提交哨兵审计值：Insert 后的审计字段必须被仓储盖戳覆盖，
        // 而非沿用提交值（否则 E04b/E04c/E04d 无法区分「仓储盖戳」与「原样透传」）。
        created = Asset.Rehydrate(
            assetId, TenantA, "EVD-0001", "Drill", "evidence insert", "tools",
            organizationId, "bay-1", AssetStatus.Available,
            assignedUserId: null, activeAssignmentId: null, maintenanceWorkflowInstanceId: null,
            concurrencyStamp: "p4a-insert-stamp",
            creationTime: sentinelCreationTime,
            lastModificationTime: sentinelModificationTime,
            creatorId: otherActorId,
            lastModifierId: otherActorId);
        created.AddDomainEvent(new AssetEvidenceEvent("inserted", DateTime.UtcNow));

        await repository.InsertAsync(created);

        Check(created.TenantId == TenantA, "E04a", "Insert 保留提交租户（与当前租户一致）");
        Check(created.CreatorId == actorId, "E04b",
            $"Insert 由仓储盖创建审计 CreatorId = 当前用户（提交值 {otherActorId} 被覆盖）");
        Check(created.LastModificationTime is null && created.LastModifierId is null, "E04c",
            "Insert 创建审计分支清空修改审计字段（提交哨兵值被清空）");
        Check(created.CreationTime != sentinelCreationTime
            && (DateTime.UtcNow - created.CreationTime).Duration() < TimeSpan.FromMinutes(1), "E04d",
            "Insert 由仓储盖 CreationTime（提交哨兵值被覆盖为当前 UTC）");
        Check(publisher.Events.Count == publishedBeforeInsert, "E04e", "提交前域事件不发布（仅提交后通知）");
    });

    Check(publisher.Events.OfType<AssetEvidenceEvent>().Any(e => e.Description == "inserted"), "E06a",
        "Insert 携带的新 DomainEvent 经真实 UoW 提交后发布");
    Check(created!.DomainEvents.Count == 0, "E06b", "发布后聚合事件被清空");
    createdStamp = created.ConcurrencyStamp;
    Check(await RawLongAsync($"SELECT COUNT(*) FROM p4a_crest_assets WHERE id = {assetId}") == 1, "E04f",
        "Insert 真实落库（原始 SQL 观测）");

    // E04g：空 Guid 主键由 IEntityIdSetter 铸键（S6 EF parity）。
    Asset? keyless = null;
    await WithWorkAsync(async scope =>
    {
        var repository = scope.ServiceProvider.GetRequiredService<PalOrmRepository<Asset, Guid, PostgreSqlProvider>>();
        keyless = new Asset(Guid.Empty, TenantA, "EVD-0002", "Lathe", "key casting", "tools",
            organizationId, null, actorId.ToString());
        await repository.InsertAsync(keyless);
    });

    Check(keyless!.Id != Guid.Empty, "E04g", "空 Guid 主键经 IEntityIdSetter 铸键（无反射）");
    Check(await RawLongAsync($"SELECT COUNT(*) FROM p4a_crest_assets WHERE id = {keyless.Id}") == 1, "E04h",
        "铸键后的行真实落库");

    Asset? loaded = null;
    DateTime? loadedCreationTime = null;
    string? stampBeforeUpdate = null;
    int publishedBeforeUpdate = publisher.Events.Count;

    await WithWorkAsync(async scope =>
    {
        var repository = scope.ServiceProvider.GetRequiredService<PalOrmRepository<Asset, Guid, PostgreSqlProvider>>();
        loaded = await repository.GetAsync(assetId);

        Check(loaded is not null, "E05a", "GetAsync 经 StaticFactory(Rehydrate) 物化成功");
        if (loaded is null)
            return;

        Check(!ReferenceEquals(loaded, created), "E05b", "物化为新实例（非缓存实例）");
        Check(loaded.Id == assetId && loaded.AssetTag == "EVD-0001" && loaded.Name == "Drill", "E05c",
            "物化标量字段往返一致");
        Check(loaded.Location == "bay-1", "E05d", "物化可空字段往返一致");
        Check(loaded.Status == AssetStatus.Available, "E05e", "物化枚举按字符串存储往返一致");
        Check((loaded.CreationTime.ToUniversalTime() - created!.CreationTime.ToUniversalTime()).Duration()
            <= TimeSpan.FromMilliseconds(1), "E05f", "物化 CreationTime 往返一致（≤1ms 容差）");
        Check(loaded.ConcurrencyStamp == createdStamp, "E05g", "物化 ConcurrencyStamp 往返一致");
        Check(loaded.DomainEvents.Count == 0, "E05h", "Rehydrate 物化不重放历史 DomainEvents（R2-03）");

        loadedCreationTime = loaded.CreationTime;
        stampBeforeUpdate = loaded.ConcurrencyStamp;

        loaded.UpdateDetails("Drill 2", "evidence update", "tools", "bay-9", actorId.ToString());
        loaded.AddDomainEvent(new AssetEvidenceEvent("updated", DateTime.UtcNow));

        // 领域方法自轮换并发戳（Asset.Touch）与仓储条件写 guard 的交互：仓储把实体当前戳当作
        // 期望旧戳，领域已先行轮换 → guard 匹配 0 行（fail-closed）。这是 Route B 直映真实领域
        // 实体时必须固化的约束：并发戳归属仓储独占，领域不得自轮换。
        bool selfRotatedRejected = false;
        try
        {
            await repository.UpdateAsync(loaded);
        }
        catch (CrestConcurrencyException)
        {
            selfRotatedRejected = true;
        }

        Check(selfRotatedRejected, "E05i0",
            "领域自轮换并发戳使条件写 guard 失配（0 行 fail-closed；并发戳须由仓储独占轮换）");

        // 还原持久化戳后走正常条件写路径。
        loaded.SetConcurrencyStamp(stampBeforeUpdate!);
        await repository.UpdateAsync(loaded);

        Check(loaded.ConcurrencyStamp != stampBeforeUpdate, "E05i", "Update 轮换并发戳");
        Check(loaded.LastModificationTime is not null && loaded.LastModifierId == actorId, "E05j",
            "Update 由仓储盖修改审计");
        Check(loaded.CreationTime == loadedCreationTime, "E05k", "Update 保全持久化创建审计（CreationTime 不被覆盖）");
        Check(publisher.Events.Count == publishedBeforeUpdate, "E05l", "Update 提交前域事件不发布");
    });

    Check(publisher.Events.OfType<AssetEvidenceEvent>().Any(e => e.Description == "updated"), "E06c",
        "Update 携带的新 DomainEvent 经真实 UoW 提交后发布");
    Check(await RawStringAsync($"SELECT name FROM p4a_crest_assets WHERE id = {assetId}") == "Drill 2", "E05m",
        "业务方法变更经仓储真实落库（原始 SQL 观测）");
    Check(await RawStringAsync($"SELECT location FROM p4a_crest_assets WHERE id = {assetId}") == "bay-9", "E05n",
        "可空字段变更真实落库");

    // E07：并发——旧戳写与按键写。
    Asset? stale = null;
    await WithWorkAsync(async scope =>
    {
        var repository = scope.ServiceProvider.GetRequiredService<PalOrmRepository<Asset, Guid, PostgreSqlProvider>>();
        stale = await repository.GetAsync(assetId);
        Check(stale is not null, "E07q", "旧戳快照读可见（用于后续条件写拒绝）");
    });

    await WithWorkAsync(async scope =>
    {
        var repository = scope.ServiceProvider.GetRequiredService<PalOrmRepository<Asset, Guid, PostgreSqlProvider>>();
        var current = await repository.GetAsync(assetId);
        if (current is null)
        {
            Check(false, "E07p", "并发前置读可见（读路径在租户门内返回目标行）");
            return;
        }

        string currentStamp = current.ConcurrencyStamp;
        current.UpdateDetails("Drill 3", "evidence rotate", "tools", "bay-10", actorId.ToString());
        // 还原持久化戳：使本次写走正常条件写路径（并发戳由仓储轮换）。
        current.SetConcurrencyStamp(currentStamp);
        await repository.UpdateAsync(current);
    });

    await WithWorkAsync(async scope =>
    {
        var repository = scope.ServiceProvider.GetRequiredService<PalOrmRepository<Asset, Guid, PostgreSqlProvider>>();
        if (stale is null)
            return;

        string staleStamp = stale.ConcurrencyStamp;
        stale.UpdateDetails("Drill stale", "stale write", "tools", "bay-11", actorId.ToString());
        // 还原快照戳：使拒绝可归因于「快照已过期」而非领域自轮换（E05i0）。
        stale.SetConcurrencyStamp(staleStamp);
        bool rejected = false;
        try
        {
            await repository.UpdateAsync(stale);
        }
        catch (CrestConcurrencyException)
        {
            rejected = true;
        }

        Check(rejected, "E07a", "旧并发戳 Update 被条件写 guard 拒绝（0 行 fail-closed）");

        bool keyedRejected = false;
        try
        {
            await repository.DeleteAsync(assetId, "stamp-does-not-exist");
        }
        catch (CrestConcurrencyException)
        {
            keyedRejected = true;
        }

        Check(keyedRejected, "E07b", "按键删除携带错误期望戳被拒绝");
    }, complete: false);

    Check(await RawStringAsync($"SELECT name FROM p4a_crest_assets WHERE id = {assetId}") == "Drill 3", "E07c",
        "被拒绝的旧戳写未改动行");

    // E08：租户隔离。
    var tenantBAssetId = Guid.NewGuid();
    tenant.SetTenantId(TenantB);
    user.SetTenantMember(actorId);
    await WithWorkAsync(async scope =>
    {
        var repository = scope.ServiceProvider.GetRequiredService<PalOrmRepository<Asset, Guid, PostgreSqlProvider>>();
        var foreign = new Asset(tenantBAssetId, TenantB, "EVD-B001", "Foreign", "tenant b", "tools",
            organizationId, null, actorId.ToString());
        await repository.InsertAsync(foreign);
    });

    tenant.SetTenantId(TenantA);
    user.SetTenantMember(actorId);
    Asset? crossTenant = null;
    await WithWorkAsync(async scope =>
    {
        var repository = scope.ServiceProvider.GetRequiredService<PalOrmRepository<Asset, Guid, PostgreSqlProvider>>();
        Check(await repository.GetAsync(tenantBAssetId) is null, "E08a", "跨租户行对当前租户不可见");
        List<Asset> visible = await repository.GetListAsync();
        Check(visible.All(a => a.TenantId == TenantA), "E08b", "读路径租户门只返回当前租户行");
    });

    await WithWorkAsync(async scope =>
    {
        var repository = scope.ServiceProvider.GetRequiredService<PalOrmRepository<Asset, Guid, PostgreSqlProvider>>();
        crossTenant = new Asset(tenantBAssetId, TenantB, "EVD-B001", "Foreign", "tenant b", "tools",
            organizationId, null, actorId.ToString());
        crossTenant.UpdateDetails("hijacked", "hijacked", "tools", null, actorId.ToString());
        // 用库内戳，排除「戳不匹配」这一干扰因，使拒绝可归因于租户谓词。
        crossTenant.SetConcurrencyStamp((await RawStringAsync(
            $"SELECT concurrency_stamp FROM p4a_crest_assets WHERE id = {tenantBAssetId}"))!);

        bool rejectedInMemory = false;
        try
        {
            await repository.UpdateAsync(crossTenant);
        }
        catch (InvalidOperationException)
        {
            rejectedInMemory = true;
        }

        Check(rejectedInMemory, "E08c", "跨租户提交在内存校验阶段被拒绝");

        crossTenant.TenantId = TenantA;
        bool rejectedByGuard = false;
        try
        {
            await repository.UpdateAsync(crossTenant);
        }
        catch (CrestConcurrencyException)
        {
            rejectedByGuard = true;
        }

        Check(rejectedByGuard, "E08d", "伪造租户的写被条件写 guard 拒绝（0 行）");
    }, complete: false);

    Check(await RawStringAsync($"SELECT name FROM p4a_crest_assets WHERE id = {tenantBAssetId}") == "Foreign", "E08e",
        "跨租户写未改动行（原始 SQL 观测）");

    // E09：数据权限（Self / Organization）。
    var foreignCreatorAssetId = Guid.NewGuid();
    user.SetTenantMember(otherActorId);
    await WithWorkAsync(async scope =>
    {
        var repository = scope.ServiceProvider.GetRequiredService<PalOrmRepository<Asset, Guid, PostgreSqlProvider>>();
        var foreignCreator = new Asset(foreignCreatorAssetId, TenantA, "EVD-S001", "Other creator", "self scope",
            "tools", organizationId, null, otherActorId.ToString());
        await repository.InsertAsync(foreignCreator);
    });

    user.SetSelfScoped(actorId);
    await WithWorkAsync(async scope =>
    {
        var repository = scope.ServiceProvider.GetRequiredService<PalOrmRepository<Asset, Guid, PostgreSqlProvider>>();
        List<Asset> mine = await repository.GetListAsync();
        Check(mine.All(a => a.CreatorId == actorId), "E09a", "Self 数据权限只读本人创建的行");
        Check(await repository.GetAsync(foreignCreatorAssetId) is null, "E09b", "Self 范围下他人行不可见");

        var hostile = new Asset(foreignCreatorAssetId, TenantA, "EVD-S001", "Other creator", "self scope",
            "tools", organizationId, null, otherActorId.ToString());
        hostile.UpdateDetails("hijacked", "hijacked", "tools", null, actorId.ToString());
        // 用库内戳，使拒绝可归因于 Self 归属谓词而非并发戳。
        hostile.SetConcurrencyStamp((await RawStringAsync(
            $"SELECT concurrency_stamp FROM p4a_crest_assets WHERE id = {foreignCreatorAssetId}"))!);

        bool rejected = false;
        try
        {
            await repository.UpdateAsync(hostile);
        }
        catch (CrestConcurrencyException)
        {
            rejected = true;
        }

        Check(rejected, "E09c", "Self 范围改他人行被归属谓词拒绝（0 行）");
    }, complete: false);

    user.SetOrganizationScoped(actorId, otherOrganizationId);
    await WithWorkAsync(async scope =>
    {
        var repository = scope.ServiceProvider.GetRequiredService<PalOrmRepository<Asset, Guid, PostgreSqlProvider>>();
        List<Asset> visible = await repository.GetListAsync();
        Check(visible.Count == 0, "E09d", "Organization 范围只读本组织行（当前无本组织行）");
    });

    // E12：物理删除（Asset 非 ISoftDelete）。
    user.SetTenantMember(actorId);
    await WithWorkAsync(async scope =>
    {
        var repository = scope.ServiceProvider.GetRequiredService<PalOrmRepository<Asset, Guid, PostgreSqlProvider>>();
        string? stamp = await RawStringAsync($"SELECT concurrency_stamp FROM p4a_crest_assets WHERE id = {assetId}");
        await repository.DeleteAsync(assetId, stamp!);
    });

    Check(await RawLongAsync($"SELECT COUNT(*) FROM p4a_crest_assets WHERE id = {assetId}") == 0, "E12a",
        "按键删除（正确期望戳）物理移除行");

    // E11 前置：清掉本轮其余 tenant-a 证据行，使两条物化路径面对完全相同的行数。
    await WithWorkAsync(async scope =>
    {
        var repository = scope.ServiceProvider.GetRequiredService<PalOrmRepository<Asset, Guid, PostgreSqlProvider>>();
        foreach (Guid leftover in new[] { keyless!.Id, foreignCreatorAssetId })
        {
            string? stamp = await RawStringAsync($"SELECT concurrency_stamp FROM p4a_crest_assets WHERE id = {leftover}");
            await repository.DeleteAsync(leftover, stamp!);
        }
    });

    // E11：查询与分配基线对照（StaticFactory vs ObjectInitializer）。
    const int BaselineRows = 500;
    var assets = new List<Asset>(BaselineRows);
    var rows = new List<BaselineAssetRow>(BaselineRows);
    for (int i = 0; i < BaselineRows; i++)
    {
        assets.Add(new Asset(Guid.NewGuid(), TenantA, $"BL-{i:D4}", $"Asset {i}", "baseline", "tools",
            organizationId, $"bay-{i % 10}", actorId.ToString()));
        rows.Add(new BaselineAssetRow
        {
            Id = Guid.NewGuid(),
            TenantId = TenantA,
            AssetTag = $"BL-{i:D4}",
            Name = $"Asset {i}",
            Description = "baseline",
            Category = "tools",
            OrganizationId = organizationId,
            Location = $"bay-{i % 10}",
            Status = AssetStatus.Available,
            ConcurrencyStamp = Guid.NewGuid().ToString("N"),
            CreationTime = DateTime.UtcNow,
            CreatorId = actorId
        });
    }

    await WithWorkAsync(async scope =>
    {
        var assetRepository = scope.ServiceProvider.GetRequiredService<PalOrmRepository<Asset, Guid, PostgreSqlProvider>>();
        var rowRepository = scope.ServiceProvider.GetRequiredService<PalOrmRepository<BaselineAssetRow, Guid, PostgreSqlProvider>>();
        await assetRepository.InsertRangeAsync(assets);
        await rowRepository.InsertRangeAsync(rows);
    });

    await WithWorkAsync(async scope =>
    {
        var assetRepository = scope.ServiceProvider.GetRequiredService<PalOrmRepository<Asset, Guid, PostgreSqlProvider>>();
        var rowRepository = scope.ServiceProvider.GetRequiredService<PalOrmRepository<BaselineAssetRow, Guid, PostgreSqlProvider>>();

        // 预热（连接/命令/物化路径首次开销不计入基线）。
        await assetRepository.GetListAsync();
        await rowRepository.GetListAsync();

        (long assetBytes, double assetMs, int assetCount) = await MeasureAsync<Asset>(() => assetRepository.GetListAsync());
        (long rowBytes, double rowMs, int rowCount) = await MeasureAsync<BaselineAssetRow>(() => rowRepository.GetListAsync());

        Check(assetCount == rowCount, "E11a", $"两条物化路径返回相同行数（{assetCount}）");
        Console.WriteLine($"[INFO] E11b StaticFactory(Asset)      alloc={assetBytes} B ({assetBytes / (double)Math.Max(assetCount, 1):F1} B/row) elapsed={assetMs:F2} ms");
        Console.WriteLine($"[INFO] E11c ObjectInitializer(Row)   alloc={rowBytes} B ({rowBytes / (double)Math.Max(rowCount, 1):F1} B/row) elapsed={rowMs:F2} ms");
        results.Add($"E11b INFO StaticFactory alloc={assetBytes} B elapsed={assetMs:F2} ms");
        results.Add($"E11c INFO ObjectInitializer alloc={rowBytes} B elapsed={rowMs:F2} ms");

        long filtered = await assetRepository.GetCountAsync(a => a.Category == "tools");
        Check(filtered == assetCount, "E11d", "有界谓词查询与全量查询共享同一强制谓词组");
    });

    Console.WriteLine();
    Console.WriteLine($"P4a Crest 侧证据：{results.Count - failures.Count}/{results.Count} 项通过");
    if (failures.Count > 0)
    {
        Console.WriteLine("FAILED:");
        foreach (string failure in failures)
            Console.WriteLine($"  - {failure}");
    }

    return failures.Count == 0 ? 0 : 1;
}
finally
{
    await ExecuteDdlAsync($"DROP SCHEMA IF EXISTS \"{schema}\" CASCADE");
}

async Task ExecuteDdlAsync(string sql)
    => await raw.ExecuteAsync(FormattableStringFactory.Create(sql));

async Task WithWorkAsync(Func<IServiceScope, Task> body, bool complete = true)
{
    using IServiceScope scope = provider.CreateScope();
    IUnitOfWorkManager manager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
    await using IUnitOfWorkScope work = manager.BeginScope();
    await work.StartAsync();
    await body(scope);
    if (complete)
        await work.CompleteAsync();
}

async Task<(long Bytes, double Milliseconds, int Count)> MeasureAsync<TEntity>(Func<Task<List<TEntity>>> read)
{
    GC.Collect();
    GC.WaitForPendingFinalizers();
    GC.Collect();

    long before = GC.GetTotalAllocatedBytes(precise: true);
    var stopwatch = Stopwatch.StartNew();
    List<TEntity> rows = await read();
    stopwatch.Stop();
    long after = GC.GetTotalAllocatedBytes(precise: true);
    return (after - before, stopwatch.Elapsed.TotalMilliseconds, rows.Count);
}

async Task<long> RawLongAsync(FormattableString sql)
{
    object? value = await raw.ScalarAsync<object>(sql);
    return value is null ? 0L : Convert.ToInt64(value);
}

async Task<string?> RawStringAsync(FormattableString sql)
    => (await raw.ScalarAsync<object>(sql)) as string;

internal sealed record AssetEvidenceEvent(string Description, DateTime OccurredOn) : IDomainEvent;

internal sealed class RecordingDomainEventPublisher : IDomainEventPublisher
{
    private readonly List<IDomainEvent> _events = new();

    public IReadOnlyList<IDomainEvent> Events
    {
        get
        {
            lock (_events)
                return _events.ToList();
        }
    }

    public Task PublishAsync(IDomainEvent domainEvent, CancellationToken cancellationToken = default)
    {
        lock (_events)
            _events.Add(domainEvent);
        return Task.CompletedTask;
    }

    public Task PublishAsync<TEvent>(TEvent domainEvent, CancellationToken cancellationToken = default)
        where TEvent : IDomainEvent
        => PublishAsync((IDomainEvent)domainEvent!, cancellationToken);
}

internal sealed class EvidenceCurrentTenant : ICurrentTenant
{
    public string? Id { get; private set; }

    public ITenantInfo? Tenant => null;

    public Task<IDisposable> ChangeAsync(string tenantId)
    {
        Id = tenantId;
        return Task.FromResult<IDisposable>(NullScope.Instance);
    }

    public IDisposable Change(ITenantInfo? tenant)
    {
        Id = tenant?.Id;
        return NullScope.Instance;
    }

    public void SetTenantId(string tenantId) => Id = tenantId;

    private sealed class NullScope : IDisposable
    {
        public static readonly NullScope Instance = new();

        public void Dispose()
        {
        }
    }
}

internal sealed class EvidenceCurrentUser : ICurrentUser
{
    public string Id { get; private set; } = string.Empty;

    public string UserName { get; private set; } = string.Empty;

    public bool IsAuthenticated { get; private set; }

    public string TenantId { get; private set; } = string.Empty;

    public string[] Roles { get; private set; } = Array.Empty<string>();

    public Guid? OrganizationId { get; private set; }

    public IReadOnlyList<Guid> OrganizationIds { get; private set; } = Array.Empty<Guid>();

    public int DataScopeValue { get; private set; }

    public bool IsSuperAdmin => false;

    public string FindClaimValue(string claimType) => string.Empty;

    public string[] FindClaimValues(string claimType) => Array.Empty<string>();

    public bool IsInRole(string roleName) => false;

    public bool IsInOrganization(Guid orgId) => OrganizationIds.Contains(orgId);

    public void SetTenantMember(Guid id)
    {
        Id = id.ToString();
        UserName = "tenant-member";
        IsAuthenticated = true;
        DataScopeValue = (int)DataScope.Tenant;
        OrganizationId = null;
        OrganizationIds = Array.Empty<Guid>();
    }

    public void SetSelfScoped(Guid id)
    {
        Id = id.ToString();
        UserName = "self-scoped";
        IsAuthenticated = true;
        DataScopeValue = (int)DataScope.Self;
        OrganizationId = null;
        OrganizationIds = Array.Empty<Guid>();
    }

    public void SetOrganizationScoped(Guid id, Guid organizationId)
    {
        Id = id.ToString();
        UserName = "org-scoped";
        IsAuthenticated = true;
        DataScopeValue = (int)DataScope.Organization;
        OrganizationId = organizationId;
        OrganizationIds = new[] { organizationId };
    }
}
