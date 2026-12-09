using CrestCreates.Sample.AssetManagement.Domain;
using CrestCreates.Sample.AssetManagement.Domain.Entities;
using FluentAssertions;
using Xunit;

namespace CrestCreates.Sample.AssetManagement.PalOrm.Tests;

[Collection("palorm-asset-store")]
public class PalOrmAssetStoreTests(PalOrmAssetStoreDatabase database)
{
    private const string TenantA = "tenant-a";
    private const string TenantB = "tenant-b";
    private readonly Guid _actor = Guid.Parse("3d2f4aec-8a9b-4b7e-9c1d-0f6a8b7c5d4e");

    [Fact]
    public async Task Versioned_ddl_covers_the_mapped_columns_and_the_aggregate_round_trips()
    {
        database.SetTenant(TenantA, _actor);
        var id = Guid.NewGuid();
        var organization = Guid.NewGuid();
        Asset? created = null;

        await database.InWorkAsync(async scope =>
        {
            created = new Asset(
                id, TenantA, "P5-0001", "Drill", "p5", "tools", organization, "bay-1", _actor.ToString());
            await database.Store(scope).AddAsync(created);
        });

        created!.CreatorId.Should().Be(_actor, "Insert 按当前用户盖创建审计");
        created.CreationTime.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromMinutes(1));
        created.ConcurrencyStamp.Should().NotBeNullOrEmpty();

        Asset? loaded = null;
        await database.InWorkAsync(async scope => loaded = await database.Store(scope).GetAsync(TenantA, id));

        loaded.Should().NotBeNull("映射行必须经钉死的 Rehydrate 工厂再水化");
        loaded!.Id.Should().Be(id);
        loaded.TenantId.Should().Be(TenantA);
        loaded.AssetTag.Should().Be("P5-0001");
        loaded.Name.Should().Be("Drill");
        loaded.Location.Should().Be("bay-1");
        loaded.OrganizationId.Should().Be(organization);
        loaded.Status.Should().Be(AssetStatus.Available);
        loaded.ConcurrencyStamp.Should().Be(created.ConcurrencyStamp, "读取不轮换戳");
        loaded.DomainEvents.Should().BeEmpty("再水化不重放历史事件");

        (await database.ValidateAssetSchemaAsync()).Should().BeEmpty(
            "版本化 DDL 脚本必须覆盖 crest.4 外部映射声明的全部列");
    }

    [Fact]
    public async Task Update_rotates_the_stamp_and_rejects_a_stale_write()
    {
        database.SetTenant(TenantA, _actor);
        var id = Guid.NewGuid();
        await database.InWorkAsync(async scope => await database.Store(scope).AddAsync(
            new Asset(id, TenantA, "P5-0002", "Lathe", "p5", "tools", null, "bay-2", _actor.ToString())));

        Asset? current = null;
        Asset? stale = null;
        await database.InWorkAsync(async scope =>
        {
            current = await database.Store(scope).GetAsync(TenantA, id);
            stale = await database.Store(scope).GetAsync(TenantA, id);
        });

        current.Should().NotBeNull();
        stale.Should().NotBeNull();
        var stampBefore = current!.ConcurrencyStamp;
        stale!.ConcurrencyStamp.Should().Be(stampBefore);

        await database.InWorkAsync(async scope =>
        {
            current.UpdateDetails("Lathe 2", "p5", "tools", "bay-9", _actor.ToString());
            current.ConcurrencyStamp.Should().Be(stampBefore, "领域方法不自轮换戳（R4-01 冻结）");
            await database.Store(scope).UpdateAsync(current, stampBefore);
        });
        current.ConcurrencyStamp.Should().NotBe(stampBefore, "Update 成功后实体携带新戳");

        await database.InWorkAsync(async scope =>
        {
            stale.UpdateDetails("Lathe stale", "p5", "tools", "bay-10", _actor.ToString());
            var act = () => database.Store(scope).UpdateAsync(stale, stampBefore);
            await act.Should().ThrowAsync<InvalidOperationException>("用过期戳的条件写必须失败");
        });

        Asset? reloaded = null;
        await database.InWorkAsync(async scope => reloaded = await database.Store(scope).GetAsync(TenantA, id));
        reloaded!.Name.Should().Be("Lathe 2", "被拒绝的过期写不得修改行");
    }

    [Fact]
    public async Task Assignment_return_and_maintenance_child_rows_commit_with_the_asset()
    {
        database.SetTenant(TenantA, _actor);
        var id = Guid.NewGuid();
        var organization = Guid.NewGuid();
        await database.InWorkAsync(async scope => await database.Store(scope).AddAsync(
            new Asset(id, TenantA, "P5-0003", "Press", "p5", "tools", organization, "bay-3", _actor.ToString())));

        AssetAssignment? assignment = null;
        string? assignStamp = null;
        await database.InWorkAsync(async scope =>
        {
            var store = database.Store(scope);
            var asset = await store.GetAsync(TenantA, id);
            var expected = asset!.ConcurrencyStamp;
            assignment = asset.Assign("user-7", organization, _actor.ToString());
            await store.SaveAssignmentAsync(asset, expected, assignment);
            assignStamp = asset.ConcurrencyStamp;
        });

        ToLong(await database.ScalarAsync(
            "SELECT COUNT(*) FROM asset_assignments WHERE id = @id AND returned_at IS NULL",
            ("id", assignment!.Id))).Should().Be(1);

        await database.InWorkAsync(async scope =>
        {
            var store = database.Store(scope);
            var asset = await store.GetAsync(TenantA, id);
            asset!.Status.Should().Be(AssetStatus.Assigned);
            asset.Return(_actor.ToString());
            await store.SaveReturnAsync(asset, assignStamp!, assignment!.Id);
        });

        ToLong(await database.ScalarAsync(
            "SELECT COUNT(*) FROM asset_assignments WHERE id = @id AND returned_at IS NOT NULL",
            ("id", assignment!.Id))).Should().Be(1);

        var maintenanceAssetId = Guid.NewGuid();
        await database.InWorkAsync(async scope => await database.Store(scope).AddAsync(
            new Asset(maintenanceAssetId, TenantA, "P5-0004", "Oven", "p5", "tools", organization, null, _actor.ToString())));

        string? pendingStamp = null;
        await database.InWorkAsync(async scope =>
        {
            var store = database.Store(scope);
            var asset = await store.GetAsync(TenantA, maintenanceAssetId);
            pendingStamp = asset!.ConcurrencyStamp;
            asset.RequestMaintenance("wf-1", _actor.ToString());
            await store.UpdateAsync(asset, pendingStamp);
        });

        var record = new MaintenanceRecord(
            Guid.NewGuid(), TenantA, maintenanceAssetId, organization,
            "wf-1", "requester-1", _actor.ToString(), "Completed", approved: true);
        await database.InWorkAsync(async scope =>
        {
            var store = database.Store(scope);
            var asset = await store.GetAsync(TenantA, maintenanceAssetId);
            asset!.Status.Should().Be(AssetStatus.MaintenancePending, "枚举按 TEXT 存储往返");
            var expected = asset.ConcurrencyStamp;
            asset.ApplyMaintenanceDecision(true, "wf-1", _actor.ToString());
            await store.SaveMaintenanceDecisionAsync(asset, expected, record);
        });

        ToLong(await database.ScalarAsync(
            "SELECT COUNT(*) FROM maintenance_records WHERE id = @id AND requested_by = 'requester-1' AND approved = TRUE",
            ("id", record.Id))).Should().Be(1);
    }

    [Fact]
    public async Task Tenant_scope_stays_fail_closed_for_reads_and_foreign_rows()
    {
        database.SetTenant(TenantB, _actor);
        var foreignId = Guid.NewGuid();
        await database.InWorkAsync(async scope => await database.Store(scope).AddAsync(
            new Asset(foreignId, TenantB, "P5-B001", "Foreign", "p5", "tools", null, null, _actor.ToString())));

        database.SetTenant(TenantA, _actor);
        Asset? foreign = null;
        IReadOnlyList<Asset> visible = Array.Empty<Asset>();
        await database.InWorkAsync(async scope =>
        {
            foreign = await database.Store(scope).GetAsync(TenantA, foreignId);
            visible = await database.Store(scope).ListAsync(TenantA);
        });

        foreign.Should().BeNull("跨租户行不可见");
        visible.Should().OnlyContain(asset => asset.TenantId == TenantA);

        await database.InWorkAsync(async scope =>
        {
            var act = () => database.Store(scope).GetAsync(TenantB, foreignId);
            await act.Should().ThrowAsync<InvalidOperationException>(
                "参数租户与当前租户不符时读取必须 fail-closed");
        });
    }

    private static long ToLong(object? value) => Convert.ToInt64(value);
}
