using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CrestCreates.Domain.Exceptions;
using FluentAssertions;
using Xunit;

namespace CrestCreates.IntegrationTests.PalOrm;

/// <summary>
/// P3 S8 写路径两条 P1 负控（评审门禁）：
/// 1) 越权按键写：条件写 guard 必须在最终 SQL 上匹配 0 行，数据库逐列零变更；
/// 2) 预读后归属变更：读-校验-写窗口内的归属并发变更由 guard 兜底，0 行且零变更。
/// 另锁定范围写 guard 在任何 SQL 执行前确定性拒绝（不产生半写）。
/// </summary>
public sealed class PalOrmWritePathScopeTests : PalOrmRepositoryTestBase
{
    private static readonly Guid CurrentUser = Guid.NewGuid();

    [Fact]
    public async Task NegativeControl1_Foreign_keyed_write_matches_zero_rows_and_database_is_byte_identical()
    {
        Tenant.Id = "tenant-a";
        User = FixedCurrentUser.SelfScoped(CurrentUser);

        var id = Guid.NewGuid();
        SeedDoc(id, tenantId: "tenant-a", name: "guarded", creatorId: Guid.NewGuid(), stamp: "stamp-0");
        var before = ReadDoc(id);

        await using (var work = await BeginWorkScopeAsync())
        {
            await work.UnitOfWorkScope.StartAsync();
            var repository = NewDocRepository(ResolveUnitOfWork(work.Scope));

            // 敌意构造：同租户、正确戳，但归属（creator）不属于当前 Self 用户。
            var hostile = Materialize(id, before);
            hostile.Name = "overwritten";
            hostile.IsDeleted = true;

            await FluentActions.Awaiting(() => repository.UpdateAsync(hostile))
                .Should().ThrowAsync<CrestConcurrencyException>(
                    "P1 负控 1：ownership predicate 在最终 UPDATE 上必须匹配 0 行");
        }

        ReadDoc(id).Should().Be(before,
            "the denied write must leave every column untouched (no partial write, no stamp rotation)");
        CountDocs().Should().Be(1);
    }

    [Fact]
    public async Task NegativeControl2_Ownership_change_after_read_yields_zero_row_write()
    {
        Tenant.Id = "tenant-a";
        User = FixedCurrentUser.SelfScoped(CurrentUser);

        var id = Guid.NewGuid();
        SeedDoc(id, tenantId: "tenant-a", name: "before", creatorId: CurrentUser, stamp: "stamp-0");

        await using (var work = await BeginWorkScopeAsync())
        {
            await work.UnitOfWorkScope.StartAsync();
            var repository = NewDocRepository(ResolveUnitOfWork(work.Scope));

            // 预读：通过正式过滤读拿到实体（此时归属可见）。
            var entity = (await repository.GetAsync(id))!;
            entity.Name = "stale-writer";

            // 并发窗口：另一写入方把归属改走（模拟交接/改派）。
            ExecuteRaw(
                $"""UPDATE "{SchemaName}".palorm_probe_doc SET creator_id = @creator WHERE id = @id""",
                ("creator", Guid.NewGuid()),
                ("id", id));

            await FluentActions.Awaiting(() => repository.UpdateAsync(entity))
                .Should().ThrowAsync<CrestConcurrencyException>(
                    "P1 负控 2：预读后归属变更必须由条件写 guard 兜底为 0 行");

            var afterConcurrentChange = ReadDoc(id);
            afterConcurrentChange.Should().NotBeNull();
            afterConcurrentChange!.Name.Should().Be("before", "the losing writer must not mutate the row");
        }

        CountDocs().Should().Be(1);
    }

    [Fact]
    public async Task Range_write_guards_reject_before_any_sql_executes()
    {
        Tenant.Id = "tenant-a";
        User = FixedCurrentUser.TenantMember(CurrentUser);

        var id = Guid.NewGuid();
        SeedDoc(id, tenantId: "tenant-a", name: "untouched", stamp: "stamp-0");
        var before = ReadDoc(id);

        await using (var work = await BeginWorkScopeAsync())
        {
            await work.UnitOfWorkScope.StartAsync();
            var repository = NewDocRepository(ResolveUnitOfWork(work.Scope));
            var entity = (await repository.GetAsync(id))!;
            entity.Name = "range-mutated";
            entity.IsDeleted = true;

            await FluentActions.Awaiting(() => repository.UpdateRangeAsync(new[] { entity }))
                .Should().ThrowAsync<NotSupportedException>(
                    "tenant-scoped entities have no per-row guard on the batch path");

            await FluentActions.Awaiting(() => repository.DeleteRangeAsync(new[] { entity }))
                .Should().ThrowAsync<NotSupportedException>(
                    "tenant-scoped entities have no per-row guard on the batch delete path");

            await FluentActions.Awaiting(() => repository.DeleteRangeAsync(d => d.Name == "untouched"))
                .Should().ThrowAsync<NotSupportedException>(
                    "the stamped batch predicate delete has no per-row expectedStamp");
        }

        ReadDoc(id).Should().Be(before, "rejected range writes must not execute any SQL against the row");
    }

    private static PalOrmProbeDoc Materialize(Guid id, DocRow? row)
    {
        row.Should().NotBeNull();
        return new PalOrmProbeDoc
        {
            Id = id,
            TenantId = row!.TenantId,
            Name = row.Name,
            IsDeleted = row.IsDeleted,
            DeletionTime = row.DeletionTime,
            DeleterId = row.DeleterId,
            ConcurrencyStamp = row.ConcurrencyStamp,
            CreatorId = row.CreatorId,
            OrganizationId = row.OrganizationId,
            CreationTime = row.CreationTime,
            LastModificationTime = row.LastModificationTime,
            LastModifierId = row.LastModifierId
        };
    }
}
