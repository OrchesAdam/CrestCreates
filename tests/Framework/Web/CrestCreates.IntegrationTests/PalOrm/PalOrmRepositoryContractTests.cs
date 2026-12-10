using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CrestCreates.Data.PalORM.Repositories;
using CrestCreates.Domain.DomainEvents;
using CrestCreates.Domain.Exceptions;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CrestCreates.IntegrationTests.PalOrm;

/// <summary>
/// P3 S8 差分契约套件（G3）：同一可观测语义在 EF 仓储（EfCoreRepositoryBase + 拦截器）与本仓储
/// （PalOrmRepository 条件写）上必须一致——租户过滤、软删隐藏、分页计数同谓词、写 0 行拒绝、
/// 并发戳失配、软删幂等、范围写拒绝。差异项（预读不存在时 EF 抛 InvalidOperationException /
/// 本实现抛 CrestConcurrencyException）见 P3 计划 §5 偏差记录；fork UPDATE 写全部非主键列
/// 由 PreservePersistedCreationAuditAsync 还原创建审计列（EF PreserveCreationAudit parity）。
/// </summary>
public sealed class PalOrmRepositoryContractTests : PalOrmRepositoryTestBase
{
    private static readonly Guid CurrentUser = Guid.NewGuid();

    [Fact]
    public async Task Read_tenant_filter_scopes_every_repository_member()
    {
        Tenant.Id = "tenant-a";
        User = FixedCurrentUser.TenantMember(CurrentUser);

        var a1 = Guid.NewGuid();
        var a2 = Guid.NewGuid();
        var a3Deleted = Guid.NewGuid();
        var b1 = Guid.NewGuid();
        SeedDoc(a1, tenantId: "tenant-a", name: "a1");
        SeedDoc(a2, tenantId: "tenant-a", name: "a2");
        SeedDoc(a3Deleted, tenantId: "tenant-a", name: "a3", isDeleted: true, deletionTime: DateTime.UtcNow);
        SeedDoc(b1, tenantId: "tenant-b", name: "b1");

        await using var work = await BeginWorkScopeAsync();
        await work.UnitOfWorkScope.StartAsync();
        var repository = NewDocRepository(ResolveUnitOfWork(work.Scope));

        (await repository.GetListAsync()).Select(d => d.Id)
            .Should().BeEquivalentTo(new[] { a1, a2 });
        (await repository.GetAsync(b1)).Should().BeNull("cross-tenant rows stay invisible");
        (await repository.GetAsync(a3Deleted)).Should().BeNull("soft-deleted rows stay invisible");
        (await repository.GetCountAsync()).Should().Be(2);
        (await repository.ExistsAsync(b1)).Should().BeFalse();
        (await repository.ExistsAsync(a3Deleted)).Should().BeFalse();
        (await repository.AnyAsync()).Should().BeTrue();
        (await repository.GetByIdsAsync(new[] { a1, b1 })).Select(d => d.Id)
            .Should().BeEquivalentTo(new[] { a1 });
        (await repository.GetCountAsync(d => d.Name == "a1")).Should().Be(1);
        (await repository.GetAsync(d => d.Name == "b1")).Should().BeNull();
        (await repository.AnyAsync(d => d.Name == "b1")).Should().BeFalse();

        await work.UnitOfWorkScope.CompleteAsync();
    }

    [Fact]
    public async Task Paging_reports_total_count_same_predicate_and_stable_pk_order()
    {
        Tenant.Id = "tenant-a";
        User = FixedCurrentUser.TenantMember(CurrentUser);

        var ids = Enumerable.Range(1, 5).Select(_ => Guid.NewGuid()).ToList();
        foreach (var id in ids)
            SeedDoc(id, tenantId: "tenant-a", name: $"m{ids.IndexOf(id) + 1}");
        SeedDoc(Guid.NewGuid(), tenantId: "tenant-b", name: "m3");

        await using var work = await BeginWorkScopeAsync();
        await work.UnitOfWorkScope.StartAsync();
        var repository = NewDocRepository(ResolveUnitOfWork(work.Scope));

        var page0 = await repository.GetPagedAsync(0, 2);
        page0.TotalCount.Should().Be(5, "cross-tenant rows must not contribute to the page count");
        page0.TotalPages.Should().Be(3);
        page0.PageIndex.Should().Be(0);
        page0.PageSize.Should().Be(2);
        page0.HasNextPage.Should().BeTrue();
        page0.HasPreviousPage.Should().BeFalse();
        page0.Items.Should().HaveCount(2);

        var page1 = await repository.GetPagedAsync(1, 2);
        var page2 = await repository.GetPagedAsync(2, 2);
        var seen = page0.Items.Concat(page1.Items).Concat(page2.Items).Select(d => d.Id).ToList();
        seen.Should().OnlyHaveUniqueItems("pages must be stable and disjoint");
        seen.Should().BeEquivalentTo(ids, "every live tenant row appears exactly once");

        var repeated = await repository.GetPagedAsync(0, 2);
        repeated.Items.Select(d => d.Id).Should().Equal(
            page0.Items.Select(d => d.Id),
            "the default primary-key order must be stable");

        var filtered = await repository.GetPagedAsync(0, 10, d => d.Name != "m3");
        var filteredCount = await repository.GetCountAsync(d => d.Name != "m3");
        filtered.TotalCount.Should().Be((int)filteredCount,
            "the page count and the count member must share the same enforced predicate");
        filtered.TotalCount.Should().Be(4);

        var descending = await repository.GetPagedAsync(0, 10, orderBy: d => d.Name, ascending: false);
        descending.Items.Select(d => d.Name).Should().BeInDescendingOrder();

        await work.UnitOfWorkScope.CompleteAsync();
    }

    [Fact]
    public async Task Insert_stamps_tenant_creation_audit_and_persists()
    {
        Tenant.Id = "tenant-a";
        User = FixedCurrentUser.TenantMember(CurrentUser);

        await using var work = await BeginWorkScopeAsync();
        await work.UnitOfWorkScope.StartAsync();
        var repository = NewDocRepository(ResolveUnitOfWork(work.Scope));

        var before = DateTime.UtcNow;
        var entity = new PalOrmProbeDoc { Id = Guid.NewGuid(), Name = "inserted" };
        var inserted = await repository.InsertAsync(entity);
        inserted.Should().BeSameAs(entity);

        entity.TenantId.Should().Be("tenant-a", "the current tenant stamps an unassigned insert");
        entity.CreationTime.Should().BeOnOrAfter(before);
        entity.CreatorId.Should().Be(CurrentUser);
        entity.LastModificationTime.Should().BeNull();
        entity.LastModifierId.Should().BeNull();

        await work.UnitOfWorkScope.CompleteAsync();

        var row = ReadDoc(entity.Id);
        row.Should().NotBeNull();
        row!.TenantId.Should().Be("tenant-a");
        row.Name.Should().Be("inserted");
        row.CreatorId.Should().Be(CurrentUser);
        row.IsDeleted.Should().BeFalse();
    }

    [Fact]
    public async Task Insert_rejects_missing_or_foreign_tenant_but_host_may_name_one()
    {
        var anonymousInsert = new PalOrmProbeDoc { Id = Guid.NewGuid(), Name = "no-tenant" };
        Tenant.Id = null;
        User = FixedCurrentUser.Anonymous();
        await using (var work = await BeginWorkScopeAsync())
        {
            await work.UnitOfWorkScope.StartAsync();
            var repository = NewDocRepository(ResolveUnitOfWork(work.Scope));
            await FluentActions.Awaiting(() => repository.InsertAsync(anonymousInsert))
                .Should().ThrowAsync<InvalidOperationException>()
                .WithMessage("*without a tenant*");
        }

        var foreignInsert = new PalOrmProbeDoc { Id = Guid.NewGuid(), Name = "foreign", TenantId = "tenant-b" };
        Tenant.Id = "tenant-a";
        await using (var work = await BeginWorkScopeAsync())
        {
            await work.UnitOfWorkScope.StartAsync();
            var repository = NewDocRepository(ResolveUnitOfWork(work.Scope));
            await FluentActions.Awaiting(() => repository.InsertAsync(foreignInsert))
                .Should().ThrowAsync<InvalidOperationException>()
                .WithMessage("*tenant 'tenant-b' while current tenant is 'tenant-a'*");
        }

        var hostNamedInsert = new PalOrmProbeDoc { Id = Guid.NewGuid(), Name = "host-seeded", TenantId = "tenant-a" };
        Tenant.Id = null;
        await using (var work = await BeginWorkScopeAsync())
        {
            await work.UnitOfWorkScope.StartAsync();
            var repository = NewDocRepository(ResolveUnitOfWork(work.Scope));
            await repository.InsertAsync(hostNamedInsert);
            await work.UnitOfWorkScope.CompleteAsync();
        }

        anonymousInsert.Id.Should().NotBeEmpty();
        DocExists(anonymousInsert.Id).Should().BeFalse("a missing-tenant insert is rejected before any row exists");
        DocExists(foreignInsert.Id).Should().BeFalse("a foreign-tenant insert is rejected before any row exists");
        ReadDoc(hostNamedInsert.Id)!.TenantId.Should().Be("tenant-a",
            "EF parity: the host may bootstrap an explicitly named tenant row");
    }

    [Fact]
    public async Task Update_rotates_stamp_stamps_modification_audit_and_keeps_loaded_creation_values()
    {
        Tenant.Id = "tenant-a";
        User = FixedCurrentUser.TenantMember(CurrentUser);

        var id = Guid.NewGuid();
        var originalCreator = Guid.NewGuid();
        var createdAt = DateTime.UtcNow.AddDays(-3);
        // PostgreSQL timestamptz 以微秒精度存储；断言前按微秒截断，避免与内存 100ns 刻度差。
        createdAt = new DateTime(createdAt.Ticks - createdAt.Ticks % 10, DateTimeKind.Utc);
        SeedDoc(id, tenantId: "tenant-a", name: "before", creatorId: originalCreator,
            stamp: "stamp-0", creationTime: createdAt);

        await using var work = await BeginWorkScopeAsync();
        await work.UnitOfWorkScope.StartAsync();
        var repository = NewDocRepository(ResolveUnitOfWork(work.Scope));

        var entity = await repository.GetAsync(id);
        entity.Should().NotBeNull();
        entity!.Name = "after";

        var before = DateTime.UtcNow;
        await repository.UpdateAsync(entity);
        entity.ConcurrencyStamp.Should().NotBe("stamp-0", "updates rotate the concurrency stamp");
        entity.LastModificationTime.Should().NotBeNull().And.BeOnOrAfter(before);
        entity.LastModifierId.Should().Be(CurrentUser);

        await work.UnitOfWorkScope.CompleteAsync();

        var row = ReadDoc(id)!;
        row.Name.Should().Be("after");
        row.ConcurrencyStamp.Should().Be(entity.ConcurrencyStamp);
        row.LastModifierId.Should().Be(CurrentUser);
        // fork UPDATE 写全部非主键列；创建审计列经预读还原（EF PreserveCreationAudit parity）。
        row.CreationTime.Should().Be(createdAt);
        row.CreatorId.Should().Be(originalCreator);
    }

    [Fact]
    public async Task Update_restores_persisted_creation_audit_when_submitted_values_are_forged()
    {
        Tenant.Id = "tenant-a";
        User = FixedCurrentUser.TenantMember(CurrentUser);

        var id = Guid.NewGuid();
        var originalCreator = Guid.NewGuid();
        var createdAt = DateTime.UtcNow.AddDays(-3);
        createdAt = new DateTime(createdAt.Ticks - createdAt.Ticks % 10, DateTimeKind.Utc);
        SeedDoc(id, tenantId: "tenant-a", name: "before", creatorId: originalCreator,
            stamp: "stamp-0", creationTime: createdAt);

        await using var work = await BeginWorkScopeAsync();
        await work.UnitOfWorkScope.StartAsync();
        var repository = NewDocRepository(ResolveUnitOfWork(work.Scope));

        var entity = await repository.GetAsync(id);
        entity.Should().NotBeNull();
        entity!.CreationTime = DateTime.UtcNow;
        entity.CreatorId = Guid.NewGuid();
        entity.Name = "after";

        await repository.UpdateAsync(entity);
        await work.UnitOfWorkScope.CompleteAsync();

        var row = ReadDoc(id)!;
        row.Name.Should().Be("after");
        row.CreationTime.Should().Be(createdAt, "EF PreserveCreationAudit parity: persisted creation values win");
        row.CreatorId.Should().Be(originalCreator);
    }

    [Fact]
    public async Task Soft_delete_restores_persisted_creation_audit_when_submitted_values_are_forged()
    {
        Tenant.Id = "tenant-a";
        User = FixedCurrentUser.TenantMember(CurrentUser);

        var id = Guid.NewGuid();
        var originalCreator = Guid.NewGuid();
        var createdAt = DateTime.UtcNow.AddDays(-3);
        createdAt = new DateTime(createdAt.Ticks - createdAt.Ticks % 10, DateTimeKind.Utc);
        SeedDoc(id, tenantId: "tenant-a", name: "doomed", creatorId: originalCreator,
            stamp: "stamp-0", creationTime: createdAt);

        await using var work = await BeginWorkScopeAsync();
        await work.UnitOfWorkScope.StartAsync();
        var repository = NewDocRepository(ResolveUnitOfWork(work.Scope));

        var entity = await repository.GetAsync(id);
        entity.Should().NotBeNull();
        entity!.CreationTime = DateTime.UtcNow;
        entity.CreatorId = Guid.NewGuid();

        await repository.DeleteAsync(entity);
        await work.UnitOfWorkScope.CompleteAsync();

        var row = ReadDoc(id)!;
        row.IsDeleted.Should().BeTrue();
        row.CreationTime.Should().Be(createdAt, "EF PreserveCreationAudit parity: persisted creation values win");
        row.CreatorId.Should().Be(originalCreator);
    }

    [Fact]
    public async Task Update_missing_row_rejects_with_concurrency_exception_and_no_write()
    {
        Tenant.Id = "tenant-a";
        User = FixedCurrentUser.TenantMember(CurrentUser);

        var missing = new PalOrmProbeDoc { Id = Guid.NewGuid(), Name = "ghost", TenantId = "tenant-a" };

        await using var work = await BeginWorkScopeAsync();
        await work.UnitOfWorkScope.StartAsync();
        var repository = NewDocRepository(ResolveUnitOfWork(work.Scope));

        await FluentActions.Awaiting(() => repository.UpdateAsync(missing))
            .Should().ThrowAsync<CrestConcurrencyException>(
                "0 rows on the conditional write means 'missing or not visible' (fail-closed)");

        CountDocs().Should().Be(0);
    }

    [Fact]
    public async Task Update_with_stale_stamp_rejects_and_preserves_persisted_row()
    {
        Tenant.Id = "tenant-a";
        User = FixedCurrentUser.TenantMember(CurrentUser);

        var id = Guid.NewGuid();
        SeedDoc(id, tenantId: "tenant-a", name: "before", stamp: "stamp-0");

        await using var work = await BeginWorkScopeAsync();
        await work.UnitOfWorkScope.StartAsync();
        var repository = NewDocRepository(ResolveUnitOfWork(work.Scope));

        var entity = (await repository.GetAsync(id))!;
        entity.Name = "mine";

        ExecuteRaw(
            $"""UPDATE "{SchemaName}".palorm_probe_doc SET concurrency_stamp = 'stamp-raw', name = 'raw' WHERE id = @id""",
            ("id", id));

        await FluentActions.Awaiting(() => repository.UpdateAsync(entity))
            .Should().ThrowAsync<CrestConcurrencyException>(
                "the stale stamp in the write guard must reject the update");

        ReadDoc(id)!.Name.Should().Be("raw", "the losing writer must not mutate the row");
    }

    [Fact]
    public async Task Failed_update_leaves_the_snapshot_untrusted_and_only_a_reread_recovers()
    {
        // R5-02: the failed attempt rotates the in-memory stamp before the guarded write, so the
        // same instance can never win a retry — only a fresh read restores a trustworthy snapshot.
        Tenant.Id = "tenant-a";
        User = FixedCurrentUser.TenantMember(CurrentUser);

        var id = Guid.NewGuid();
        SeedDoc(id, tenantId: "tenant-a", name: "before", stamp: "stamp-0");

        await using var work = await BeginWorkScopeAsync();
        await work.UnitOfWorkScope.StartAsync();
        var repository = NewDocRepository(ResolveUnitOfWork(work.Scope));

        var entity = (await repository.GetAsync(id))!;
        entity.Name = "mine";

        ExecuteRaw(
            $"""UPDATE "{SchemaName}".palorm_probe_doc SET concurrency_stamp = 'stamp-raw', name = 'raw' WHERE id = @id""",
            ("id", id));

        await FluentActions.Awaiting(() => repository.UpdateAsync(entity))
            .Should().ThrowAsync<CrestConcurrencyException>();
        entity.ConcurrencyStamp.Should().NotBe("stamp-0", "the failed attempt rotated the in-memory stamp");

        await FluentActions.Awaiting(() => repository.UpdateAsync(entity))
            .Should().ThrowAsync<CrestConcurrencyException>(
                "the same instance must keep failing until it is re-read");

        ReadDoc(id)!.Name.Should().Be("raw");

        var fresh = (await repository.GetAsync(id))!;
        fresh.ConcurrencyStamp.Should().Be("stamp-raw");
        fresh.Name = "recovered";
        await repository.UpdateAsync(fresh);
        await work.UnitOfWorkScope.CompleteAsync();

        ReadDoc(id)!.Name.Should().Be("recovered", "the re-read snapshot commits");
    }

    [Fact]
    public async Task Abandoned_unit_of_work_rolls_back_the_update_and_the_snapshot_stays_untrusted()
    {
        // R5-02: abandoning the transaction keeps the database untouched, but the in-memory stamp
        // was already rotated — reusing the snapshot in the next unit of work must fail, re-read wins.
        Tenant.Id = "tenant-a";
        User = FixedCurrentUser.TenantMember(CurrentUser);

        var id = Guid.NewGuid();
        SeedDoc(id, tenantId: "tenant-a", name: "before", stamp: "stamp-0");

        PalOrmProbeDoc abandonedEntity;
        await using (var abandoned = await BeginWorkScopeAsync())
        {
            await abandoned.UnitOfWorkScope.StartAsync();
            var repository = NewDocRepository(ResolveUnitOfWork(abandoned.Scope));
            abandonedEntity = (await repository.GetAsync(id))!;
            abandonedEntity.Name = "mine";
            await repository.UpdateAsync(abandonedEntity);
            // No CompleteAsync: disposing the scope abandons (rolls back) the transaction.
        }

        abandonedEntity.ConcurrencyStamp.Should().NotBe("stamp-0",
            "the repository rotates the in-memory stamp before the transactional write");
        ReadDoc(id)!.Name.Should().Be("before", "the abandoned unit of work must discard the update");
        ReadDoc(id)!.ConcurrencyStamp.Should().Be("stamp-0");

        await using (var work = await BeginWorkScopeAsync())
        {
            await work.UnitOfWorkScope.StartAsync();
            var repository = NewDocRepository(ResolveUnitOfWork(work.Scope));

            await FluentActions.Awaiting(() => repository.UpdateAsync(abandonedEntity))
                .Should().ThrowAsync<CrestConcurrencyException>(
                    "a snapshot from the abandoned unit of work must not be reused");

            var fresh = (await repository.GetAsync(id))!;
            fresh.ConcurrencyStamp.Should().Be("stamp-0");
            fresh.Name = "recovered";
            await repository.UpdateAsync(fresh);
            await work.UnitOfWorkScope.CompleteAsync();
        }

        ReadDoc(id)!.Name.Should().Be("recovered", "only the re-read snapshot may commit");
    }

    [Fact]
    public async Task Soft_delete_marks_state_rotates_stamp_and_repeat_delete_is_noop()
    {
        Tenant.Id = "tenant-a";
        User = FixedCurrentUser.TenantMember(CurrentUser);

        var id = Guid.NewGuid();
        SeedDoc(id, tenantId: "tenant-a", name: "victim", stamp: "stamp-0");

        await using var work = await BeginWorkScopeAsync();
        await work.UnitOfWorkScope.StartAsync();
        var repository = NewDocRepository(ResolveUnitOfWork(work.Scope));

        var entity = (await repository.GetAsync(id))!;
        var before = DateTime.UtcNow;
        await repository.DeleteAsync(entity);

        entity.IsDeleted.Should().BeTrue();
        entity.DeletionTime.Should().NotBeNull().And.BeOnOrAfter(before);
        entity.DeleterId.Should().Be(CurrentUser);
        entity.ConcurrencyStamp.Should().NotBe("stamp-0");

        (await repository.GetAsync(id)).Should().BeNull("the soft-deleted row is hidden from the repository");

        await FluentActions.Awaiting(() => repository.DeleteAsync(entity))
            .Should().NotThrowAsync("deleting an already soft-deleted entity is idempotent");

        await work.UnitOfWorkScope.CompleteAsync();

        var row = ReadDoc(id)!;
        row.IsDeleted.Should().BeTrue();
        row.DeletionTime.Should().NotBeNull();
        row.DeleterId.Should().Be(CurrentUser);
        row.Name.Should().Be("victim", "soft delete must not remove or rewrite business columns");
        CountDocs("tenant-a").Should().Be(1);
    }

    [Fact]
    public async Task Delete_by_id_soft_deletes_and_unknown_id_is_indistinguishable_noop()
    {
        Tenant.Id = "tenant-a";
        User = FixedCurrentUser.TenantMember(CurrentUser);

        var id = Guid.NewGuid();
        SeedDoc(id, tenantId: "tenant-a", name: "by-id");

        await using var work = await BeginWorkScopeAsync();
        await work.UnitOfWorkScope.StartAsync();
        var repository = NewDocRepository(ResolveUnitOfWork(work.Scope));

        await repository.DeleteAsync(id);
        (await repository.GetAsync(id)).Should().BeNull();

        await FluentActions.Awaiting(() => repository.DeleteAsync(Guid.NewGuid()))
            .Should().NotThrowAsync("a missing row is a no-op for the unstamped delete-by-id route");

        await work.UnitOfWorkScope.CompleteAsync();

        ReadDoc(id)!.IsDeleted.Should().BeTrue();
        CountDocs("tenant-a").Should().Be(1);
    }

    [Fact]
    public async Task Stamped_delete_rejects_mismatched_expected_stamp_and_accepts_matching_one()
    {
        Tenant.Id = "tenant-a";
        User = FixedCurrentUser.TenantMember(CurrentUser);

        var id = Guid.NewGuid();
        SeedDoc(id, tenantId: "tenant-a", name: "stamped", stamp: "stamp-0");

        await using var work = await BeginWorkScopeAsync();
        await work.UnitOfWorkScope.StartAsync();
        var repository = NewDocRepository(ResolveUnitOfWork(work.Scope));

        await FluentActions.Awaiting(() => repository.DeleteAsync(id, "stamp-wrong"))
            .Should().ThrowAsync<CrestConcurrencyException>(
                "EF parity: a stamped delete with a mismatched expected stamp fails closed");
        (await repository.GetAsync(id)).Should().NotBeNull("the rejected delete leaves the row live inside the transaction");

        await repository.DeleteAsync(id, "stamp-0");
        (await repository.GetAsync(id)).Should().BeNull("the matching expected stamp lets the soft delete through");

        await work.UnitOfWorkScope.CompleteAsync();

        ReadDoc(id)!.IsDeleted.Should().BeTrue("the matching soft delete commits");
    }

    [Fact]
    public async Task GetQueryable_surface_is_outside_the_bounded_contract()
    {
        Tenant.Id = "tenant-a";
        User = FixedCurrentUser.TenantMember(CurrentUser);

        await using var work = await BeginWorkScopeAsync();
        await work.UnitOfWorkScope.StartAsync();
        var repository = NewDocRepository(ResolveUnitOfWork(work.Scope));

        Action plain = () => repository.GetQueryable();
        Action unfiltered = () => repository.GetQueryableUnfiltered();
        plain.Should().Throw<NotSupportedException>().WithMessage("*bounded contract*");
        unfiltered.Should().Throw<NotSupportedException>().WithMessage("*bounded contract*");
    }

    [Fact]
    public async Task Repository_requires_an_active_unit_of_work_transaction()
    {
        Tenant.Id = "tenant-a";
        User = FixedCurrentUser.TenantMember(CurrentUser);

        using var scope = Provider.CreateScope();
        var repository = NewDocRepository(ResolveUnitOfWork(scope));

        await FluentActions.Awaiting(() => repository.GetListAsync())
            .Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*PORM-I02*");
    }

    [Fact]
    public async Task Range_update_rejects_tenant_scoped_entities_before_any_sql()
    {
        Tenant.Id = "tenant-a";
        User = FixedCurrentUser.TenantMember(CurrentUser);

        var id = Guid.NewGuid();
        SeedDoc(id, tenantId: "tenant-a", name: "before");

        await using var work = await BeginWorkScopeAsync();
        await work.UnitOfWorkScope.StartAsync();
        var repository = NewDocRepository(ResolveUnitOfWork(work.Scope));

        var entity = (await repository.GetAsync(id))!;
        entity.Name = "modified";

        await FluentActions.Awaiting(() => repository.UpdateRangeAsync(new[] { entity }))
            .Should().ThrowAsync<NotSupportedException>()
            .WithMessage("*tenant-scoped*");

        ReadDoc(id)!.Name.Should().Be("before", "the rejected range write must not touch the row");
    }

    [Fact]
    public async Task Range_update_bulk_updates_plain_entities()
    {
        User = FixedCurrentUser.TenantMember(CurrentUser);

        var n1 = Guid.NewGuid();
        var n2 = Guid.NewGuid();
        SeedNote(n1, "one");
        SeedNote(n2, "two");

        await using var work = await BeginWorkScopeAsync();
        await work.UnitOfWorkScope.StartAsync();
        var repository = NewNoteRepository(ResolveUnitOfWork(work.Scope));

        var notes = await repository.GetListAsync();
        notes.Should().HaveCount(2);
        foreach (var note in notes)
            note.Title += "-updated";

        await repository.UpdateRangeAsync(notes);
        await work.UnitOfWorkScope.CompleteAsync();

        ReadNoteTitle(n1).Should().EndWith("-updated");
        ReadNoteTitle(n2).Should().EndWith("-updated");
    }

    [Fact]
    public async Task Predicate_and_entity_range_deletes_soft_delete_and_keep_rows()
    {
        User = FixedCurrentUser.TenantMember(CurrentUser);

        var keep = Guid.NewGuid();
        var kill1 = Guid.NewGuid();
        var kill2 = Guid.NewGuid();
        var byEntities = Guid.NewGuid();
        SeedSoftNote(keep, "keep");
        SeedSoftNote(kill1, "kill");
        SeedSoftNote(kill2, "kill");
        SeedSoftNote(byEntities, "by-entities");

        await using var work = await BeginWorkScopeAsync();
        await work.UnitOfWorkScope.StartAsync();
        var repository = NewSoftNoteRepository(ResolveUnitOfWork(work.Scope));

        await repository.DeleteRangeAsync(n => n.Title == "kill");

        var loaded = await repository.GetAsync(byEntities);
        loaded.Should().NotBeNull();
        await repository.DeleteRangeAsync(new[] { loaded! });

        await work.UnitOfWorkScope.CompleteAsync();

        var kept = ReadSoftNote(keep)!;
        kept.IsDeleted.Should().BeFalse();
        foreach (var id in new[] { kill1, kill2, byEntities })
        {
            var row = ReadSoftNote(id)!;
            row.IsDeleted.Should().BeTrue();
            row.DeletionTime.Should().NotBeNull();
            row.DeleterId.Should().Be(CurrentUser, "soft deletes stamp the acting user");
        }

        CountSoftNotes().Should().Be(4, "soft delete keeps every row physically present");
    }

    [Fact]
    public async Task Predicate_range_delete_physically_removes_plain_entities()
    {
        User = FixedCurrentUser.TenantMember(CurrentUser);

        var keep = Guid.NewGuid();
        var kill = Guid.NewGuid();
        SeedNote(keep, "keep");
        SeedNote(kill, "kill-me");

        await using var work = await BeginWorkScopeAsync();
        await work.UnitOfWorkScope.StartAsync();
        var repository = NewNoteRepository(ResolveUnitOfWork(work.Scope));

        await repository.DeleteRangeAsync(n => n.Title == "kill-me");
        await work.UnitOfWorkScope.CompleteAsync();

        NoteExists(keep).Should().BeTrue();
        NoteExists(kill).Should().BeFalse("entities without soft delete are physically removed");
    }

    [Fact]
    public async Task Insert_tracks_domain_events_and_publishes_them_after_commit()
    {
        User = FixedCurrentUser.TenantMember(CurrentUser);

        await using var work = await BeginWorkScopeAsync();
        await work.UnitOfWorkScope.StartAsync();
        var repository = NewTrackedRepository(ResolveUnitOfWork(work.Scope));

        var tracked = new PalOrmProbeTracked { Id = Guid.NewGuid(), Title = "eventful" };
        tracked.AddDomainEvent(new PalOrmProbeEvent("note-inserted", DateTime.UtcNow));

        await repository.InsertAsync(tracked);
        PublishedEvents.Events.Should().BeEmpty("domain events are published only after a confirmed commit");

        await work.UnitOfWorkScope.CompleteAsync();

        PublishedEvents.Events.OfType<PalOrmProbeEvent>().Should()
            .ContainSingle(e => e.Description == "note-inserted");
        ((IHasDomainEvents)tracked).DomainEvents.Should().BeEmpty(
            "published events are cleared from the aggregate");
    }
}
