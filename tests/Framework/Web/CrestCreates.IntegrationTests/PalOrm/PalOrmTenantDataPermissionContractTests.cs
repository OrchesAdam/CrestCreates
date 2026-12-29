using System;
using System.Linq;
using System.Threading.Tasks;
using CrestCreates.Domain.Exceptions;
using CrestCreates.Domain.Shared.Enums;
using FluentAssertions;
using Xunit;

namespace CrestCreates.IntegrationTests.PalOrm;

/// <summary>
/// P3 S8 租户 / 数据权限矩阵：读侧 Self/Organization/OrganizationAndSub/Tenant/匿名 五种身份在
/// 租户门之上叠加归属谓词；写侧越权路径全部 fail-closed——跨租户提交内存拒绝、伪造租户/归属由
/// 条件写 guard 兜底（0 行 = 不存在或不可见），宿主按键写只作用于共享行（P3 D6 语义）。
/// </summary>
public sealed class PalOrmTenantDataPermissionContractTests : PalOrmRepositoryTestBase
{
    private static readonly Guid CurrentUser = Guid.NewGuid();

    [Fact]
    public async Task Self_scope_reads_only_own_rows_within_the_tenant()
    {
        Tenant.Id = "tenant-a";
        User = FixedCurrentUser.SelfScoped(CurrentUser);

        var mine = Guid.NewGuid();
        var foreign = Guid.NewGuid();
        var crossTenantMine = Guid.NewGuid();
        SeedDoc(mine, tenantId: "tenant-a", name: "mine", creatorId: CurrentUser);
        SeedDoc(foreign, tenantId: "tenant-a", name: "foreign", creatorId: Guid.NewGuid());
        SeedDoc(crossTenantMine, tenantId: "tenant-b", name: "cross", creatorId: CurrentUser);

        await using var work = await BeginWorkScopeAsync();
        await work.UnitOfWorkScope.StartAsync();
        var repository = NewDocRepository(ResolveUnitOfWork(work.Scope));

        (await repository.GetListAsync()).Select(d => d.Id).Should().BeEquivalentTo(new[] { mine });
        (await repository.GetAsync(foreign)).Should().BeNull("same-tenant foreign-creator rows stay hidden for Self scope");
        (await repository.GetCountAsync()).Should().Be(1);
        (await repository.GetPagedAsync(0, 10)).TotalCount.Should().Be(1);
        (await repository.AnyAsync(d => d.Name == "foreign")).Should().BeFalse();

        await work.UnitOfWorkScope.CompleteAsync();
    }

    [Fact]
    public async Task Organization_scope_reads_only_the_current_organization()
    {
        Tenant.Id = "tenant-a";
        var organization = Guid.NewGuid();
        User = FixedCurrentUser.OrganizationScoped(CurrentUser, organization);

        var orgMine = Guid.NewGuid();
        var orgForeign = Guid.NewGuid();
        var otherOrgMine = Guid.NewGuid();
        SeedDoc(orgMine, tenantId: "tenant-a", name: "org-mine", creatorId: CurrentUser, organizationId: organization);
        SeedDoc(orgForeign, tenantId: "tenant-a", name: "org-foreign", creatorId: Guid.NewGuid(), organizationId: organization);
        SeedDoc(otherOrgMine, tenantId: "tenant-a", name: "other-org", creatorId: CurrentUser, organizationId: Guid.NewGuid());

        await using var work = await BeginWorkScopeAsync();
        await work.UnitOfWorkScope.StartAsync();
        var repository = NewDocRepository(ResolveUnitOfWork(work.Scope));

        (await repository.GetListAsync()).Select(d => d.Id)
            .Should().BeEquivalentTo(new[] { orgMine, orgForeign },
                "the Organization scope filters by organization, not by creator");

        await work.UnitOfWorkScope.CompleteAsync();
    }

    [Fact]
    public async Task OrganizationAndSub_scope_reads_the_organization_list()
    {
        Tenant.Id = "tenant-a";
        var org1 = Guid.NewGuid();
        var org2 = Guid.NewGuid();
        var org3 = Guid.NewGuid();
        User = FixedCurrentUser.OrganizationAndSubScoped(CurrentUser, org1, org2);

        var inOrg1 = Guid.NewGuid();
        var inOrg2 = Guid.NewGuid();
        var inOrg3 = Guid.NewGuid();
        var noOrg = Guid.NewGuid();
        SeedDoc(inOrg1, tenantId: "tenant-a", name: "o1", organizationId: org1);
        SeedDoc(inOrg2, tenantId: "tenant-a", name: "o2", organizationId: org2);
        SeedDoc(inOrg3, tenantId: "tenant-a", name: "o3", organizationId: org3);
        SeedDoc(noOrg, tenantId: "tenant-a", name: "none");

        await using var work = await BeginWorkScopeAsync();
        await work.UnitOfWorkScope.StartAsync();
        var repository = NewDocRepository(ResolveUnitOfWork(work.Scope));

        (await repository.GetListAsync()).Select(d => d.Id)
            .Should().BeEquivalentTo(new[] { inOrg1, inOrg2 });

        await work.UnitOfWorkScope.CompleteAsync();
    }

    [Fact]
    public async Task Tenant_scope_is_unrestricted_inside_the_tenant()
    {
        Tenant.Id = "tenant-a";
        User = FixedCurrentUser.TenantMember(CurrentUser);

        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        SeedDoc(first, tenantId: "tenant-a", creatorId: CurrentUser, organizationId: Guid.NewGuid());
        SeedDoc(second, tenantId: "tenant-a", creatorId: Guid.NewGuid(), organizationId: Guid.NewGuid());

        await using var work = await BeginWorkScopeAsync();
        await work.UnitOfWorkScope.StartAsync();
        var repository = NewDocRepository(ResolveUnitOfWork(work.Scope));

        (await repository.GetListAsync()).Select(d => d.Id).Should().BeEquivalentTo(new[] { first, second });

        await work.UnitOfWorkScope.CompleteAsync();
    }

    [Fact]
    public async Task Unauthenticated_reads_keep_the_tenant_gate_without_ownership_predicates()
    {
        Tenant.Id = "tenant-a";
        User = FixedCurrentUser.Anonymous();

        var own = Guid.NewGuid();
        var foreign = Guid.NewGuid();
        var crossTenant = Guid.NewGuid();
        SeedDoc(own, tenantId: "tenant-a", creatorId: CurrentUser);
        SeedDoc(foreign, tenantId: "tenant-a", creatorId: Guid.NewGuid());
        SeedDoc(crossTenant, tenantId: "tenant-b", creatorId: CurrentUser);

        await using var work = await BeginWorkScopeAsync();
        await work.UnitOfWorkScope.StartAsync();
        var repository = NewDocRepository(ResolveUnitOfWork(work.Scope));

        (await repository.GetListAsync()).Select(d => d.Id)
            .Should().BeEquivalentTo(new[] { own, foreign },
                "internal scopes without an authenticated user keep the tenant gate only; HTTP entry points enforce authentication");

        await work.UnitOfWorkScope.CompleteAsync();
    }

    [Fact]
    public async Task Restricted_scopes_without_required_facts_are_denied()
    {
        Tenant.Id = "tenant-a";
        var id = Guid.NewGuid();
        SeedDoc(id, tenantId: "tenant-a", name: "seed", creatorId: CurrentUser);

        await using var work = await BeginWorkScopeAsync();
        await work.UnitOfWorkScope.StartAsync();

        User = new FixedCurrentUser
        {
            Id = "not-a-guid",
            IsAuthenticated = true,
            DataScopeValue = (int)DataScope.Self
        };
        var selfRepository = NewDocRepository(ResolveUnitOfWork(work.Scope));
        (await selfRepository.GetListAsync()).Should().BeEmpty("Self scope needs a valid subject id and creator marker");

        User = new FixedCurrentUser
        {
            Id = CurrentUser.ToString(),
            IsAuthenticated = true,
            DataScopeValue = (int)DataScope.Organization
        };
        var orgRepository = NewDocRepository(ResolveUnitOfWork(work.Scope));
        (await orgRepository.GetListAsync()).Should().BeEmpty("Organization scope needs a resolved organization id");

        User = new FixedCurrentUser
        {
            Id = CurrentUser.ToString(),
            IsAuthenticated = true,
            DataScopeValue = (int)DataScope.OrganizationAndSub,
            OrganizationIds = Array.Empty<Guid>()
        };
        var orgSubRepository = NewDocRepository(ResolveUnitOfWork(work.Scope));
        (await orgSubRepository.GetListAsync()).Should().BeEmpty("OrganizationAndSub scope needs at least one organization root");

        User = new FixedCurrentUser
        {
            Id = CurrentUser.ToString(),
            IsAuthenticated = true,
            DataScopeValue = 99
        };
        var invalidRepository = NewDocRepository(ResolveUnitOfWork(work.Scope));
        (await invalidRepository.GetListAsync()).Should().BeEmpty("unknown data-scope values fail closed");

        await work.UnitOfWorkScope.CompleteAsync();
    }

    [Fact]
    public async Task Cross_tenant_entity_update_rejects_in_memory_and_never_mutates_the_row()
    {
        Tenant.Id = "tenant-a";
        User = FixedCurrentUser.TenantMember(CurrentUser);

        var id = Guid.NewGuid();
        SeedDoc(id, tenantId: "tenant-b", name: "other-tenant", stamp: "stamp-0");
        var hostile = Materialize(id, ReadDoc(id));

        await using var work = await BeginWorkScopeAsync();
        await work.UnitOfWorkScope.StartAsync();
        var repository = NewDocRepository(ResolveUnitOfWork(work.Scope));

        hostile.Name = "overwritten";
        await FluentActions.Awaiting(() => repository.UpdateAsync(hostile))
            .Should().ThrowAsync<InvalidOperationException>(
                "the submitted tenant must match the current tenant before any conditional write");

        ReadDoc(id)!.Name.Should().Be("other-tenant");
    }

    [Fact]
    public async Task Forged_tenant_update_is_rejected_by_the_guard_with_zero_rows()
    {
        Tenant.Id = "tenant-a";
        User = FixedCurrentUser.TenantMember(CurrentUser);

        var id = Guid.NewGuid();
        SeedDoc(id, tenantId: "tenant-b", name: "other-tenant", stamp: "stamp-0");

        // 敌意调用方伪造提交租户：内存校验可被绕过，条件写 guard 的租户谓词必须兜底。
        var forged = Materialize(id, ReadDoc(id));
        forged.TenantId = "tenant-a";
        forged.Name = "overwritten";

        await using var work = await BeginWorkScopeAsync();
        await work.UnitOfWorkScope.StartAsync();
        var repository = NewDocRepository(ResolveUnitOfWork(work.Scope));

        await FluentActions.Awaiting(() => repository.UpdateAsync(forged))
            .Should().ThrowAsync<CrestConcurrencyException>(
                "the tenant predicate on the final UPDATE must match zero rows");

        var row = ReadDoc(id)!;
        row.Name.Should().Be("other-tenant");
        row.TenantId.Should().Be("tenant-b");
    }

    [Fact]
    public async Task Self_scoped_update_of_a_foreign_creator_row_is_rejected_by_the_guard()
    {
        Tenant.Id = "tenant-a";
        User = FixedCurrentUser.SelfScoped(CurrentUser);

        var id = Guid.NewGuid();
        SeedDoc(id, tenantId: "tenant-a", name: "before", creatorId: Guid.NewGuid(), stamp: "stamp-0");
        var hostile = Materialize(id, ReadDoc(id));
        hostile.Name = "hijacked";

        await using var work = await BeginWorkScopeAsync();
        await work.UnitOfWorkScope.StartAsync();
        var repository = NewDocRepository(ResolveUnitOfWork(work.Scope));

        await FluentActions.Awaiting(() => repository.UpdateAsync(hostile))
            .Should().ThrowAsync<CrestConcurrencyException>(
                "the Self ownership predicate on the final UPDATE must match zero rows");

        ReadDoc(id)!.Name.Should().Be("before");
    }

    [Fact]
    public async Task Self_scoped_soft_delete_of_a_foreign_creator_row_is_rejected_by_the_guard()
    {
        Tenant.Id = "tenant-a";
        User = FixedCurrentUser.SelfScoped(CurrentUser);

        var id = Guid.NewGuid();
        SeedDoc(id, tenantId: "tenant-a", name: "protected", creatorId: Guid.NewGuid(), stamp: "stamp-0");
        var hostile = Materialize(id, ReadDoc(id));

        await using var work = await BeginWorkScopeAsync();
        await work.UnitOfWorkScope.StartAsync();
        var repository = NewDocRepository(ResolveUnitOfWork(work.Scope));

        await FluentActions.Awaiting(() => repository.DeleteAsync(hostile))
            .Should().ThrowAsync<CrestConcurrencyException>(
                "the ownership predicate on the soft-delete UPDATE must match zero rows");

        var row = ReadDoc(id)!;
        row.IsDeleted.Should().BeFalse();
        row.Name.Should().Be("protected");
    }

    [Fact]
    public async Task Self_scoped_delete_by_id_of_a_foreign_row_is_an_indistinguishable_noop()
    {
        Tenant.Id = "tenant-a";
        User = FixedCurrentUser.SelfScoped(CurrentUser);

        var id = Guid.NewGuid();
        SeedDoc(id, tenantId: "tenant-a", name: "foreign", creatorId: Guid.NewGuid());

        await using var work = await BeginWorkScopeAsync();
        await work.UnitOfWorkScope.StartAsync();
        var repository = NewDocRepository(ResolveUnitOfWork(work.Scope));

        await FluentActions.Awaiting(() => repository.DeleteAsync(id))
            .Should().NotThrowAsync("rows outside the read scope are indistinguishable from missing rows");

        ReadDoc(id)!.IsDeleted.Should().BeFalse();
    }

    [Fact]
    public async Task Count_paging_and_aggregates_share_the_scope_predicate()
    {
        Tenant.Id = "tenant-a";
        User = FixedCurrentUser.SelfScoped(CurrentUser);

        for (var i = 0; i < 3; i++)
            SeedDoc(Guid.NewGuid(), tenantId: "tenant-a", name: $"mine-{i}", creatorId: CurrentUser);
        for (var i = 0; i < 2; i++)
            SeedDoc(Guid.NewGuid(), tenantId: "tenant-a", name: $"foreign-{i}", creatorId: Guid.NewGuid());

        await using var work = await BeginWorkScopeAsync();
        await work.UnitOfWorkScope.StartAsync();
        var repository = NewDocRepository(ResolveUnitOfWork(work.Scope));

        (await repository.GetCountAsync()).Should().Be(3);
        (await repository.GetCountAsync(d => d.Name != "mine-0")).Should().Be(2);
        (await repository.AnyAsync(d => d.Name == "foreign-0")).Should().BeFalse();
        (await repository.GetPagedAsync(0, 10)).TotalCount.Should().Be(3);
        (await repository.GetPagedAsync(1, 2)).Items.Should().HaveCount(1);

        await work.UnitOfWorkScope.CompleteAsync();
    }

    [Fact]
    public async Task Host_context_keyed_delete_only_targets_shared_rows()
    {
        Tenant.Id = null;
        User = FixedCurrentUser.Anonymous();

        var id = Guid.NewGuid();
        SeedDoc(id, tenantId: "tenant-a", name: "tenant-owned", stamp: "stamp-0");

        await using var work = await BeginWorkScopeAsync();
        await work.UnitOfWorkScope.StartAsync();
        var repository = NewDocRepository(ResolveUnitOfWork(work.Scope));

        await FluentActions.Awaiting(() => repository.DeleteAsync(id, "stamp-0"))
            .Should().ThrowAsync<CrestConcurrencyException>(
                "P3 D6: keyed writes take the tenant from the current context; "
                + "the host only targets shared rows, so a named-tenant row matches zero rows");

        var row = ReadDoc(id)!;
        row.IsDeleted.Should().BeFalse();
        row.TenantId.Should().Be("tenant-a");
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
