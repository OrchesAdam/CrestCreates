using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.Domain.DataFilter;
using CrestCreates.Domain.Shared.Entities.Auditing;
using CrestCreates.Domain.Shared.Enums;
using CrestCreates.Infrastructure.DataFilter;
using FluentAssertions;
using Xunit;

namespace CrestCreates.Infrastructure.Tests.DataFilter;

public class DataPermissionFilterTests
{
    private static readonly Guid UserId = Guid.NewGuid();
    private static readonly Guid OrganizationId = Guid.NewGuid();

    [Fact]
    public async Task Unauthenticated_query_is_denied()
    {
        var filter = CreateFilter(new TestCurrentUser { IsAuthenticated = false });
        var query = new[] { new ScopedEntity { TenantId = "tenant-a" } }.AsQueryable();

        var result = await filter.ApplyFilterAsync(query);
        var tenantResult = await filter.ApplyTenantFilterAsync(query);
        var orgResult = await filter.ApplyOrganizationFilterAsync(query);

        result.Should().BeEmpty();
        tenantResult.Should().BeEmpty();
        orgResult.Should().BeEmpty();
    }

    [Fact]
    public async Task Self_scope_without_creator_marker_or_valid_user_id_is_denied()
    {
        var entity = new PlainEntity { Name = "plain" };
        var query = new[] { entity }.AsQueryable();

        var withoutMarker = CreateFilter(new TestCurrentUser
        {
            IsAuthenticated = true,
            Id = UserId.ToString(),
            TenantId = "tenant-a",
            DataScopeValue = (int)DataScope.Self
        });
        (await withoutMarker.ApplyFilterAsync(query)).Should().BeEmpty();

        var invalidUserId = CreateFilter(new TestCurrentUser
        {
            IsAuthenticated = true,
            Id = "not-a-guid",
            TenantId = "tenant-a",
            DataScopeValue = (int)DataScope.Self
        });
        var creatorQuery = new[] { new ScopedEntity { TenantId = "tenant-a", CreatorId = UserId } }.AsQueryable();
        (await invalidUserId.ApplyFilterAsync(creatorQuery)).Should().BeEmpty();
    }

    [Fact]
    public async Task Self_scope_filters_by_creator_within_tenant()
    {
        var mine = new ScopedEntity { TenantId = "tenant-a", CreatorId = UserId };
        var foreign = new ScopedEntity { TenantId = "tenant-a", CreatorId = Guid.NewGuid() };
        var filter = CreateFilter(new TestCurrentUser
        {
            IsAuthenticated = true,
            Id = UserId.ToString(),
            TenantId = "tenant-a",
            DataScopeValue = (int)DataScope.Self
        });

        var result = await filter.ApplyFilterAsync(new[] { mine, foreign }.AsQueryable());

        result.Should().ContainSingle().Which.Should().BeSameAs(mine);
    }

    [Fact]
    public async Task Organization_scope_without_organization_fact_or_marker_is_denied()
    {
        var scoped = new[] { new ScopedEntity { TenantId = "tenant-a", OrganizationId = OrganizationId } }.AsQueryable();
        var plain = new[] { new PlainEntity() }.AsQueryable();

        var withoutOrg = CreateFilter(new TestCurrentUser
        {
            IsAuthenticated = true,
            Id = UserId.ToString(),
            TenantId = "tenant-a",
            DataScopeValue = (int)DataScope.Organization
        });
        (await withoutOrg.ApplyFilterAsync(scoped)).Should().BeEmpty();
        (await withoutOrg.ApplyOrganizationFilterAsync(scoped)).Should().BeEmpty();

        var withoutMarker = CreateFilter(new TestCurrentUser
        {
            IsAuthenticated = true,
            Id = UserId.ToString(),
            TenantId = "tenant-a",
            OrganizationId = OrganizationId,
            DataScopeValue = (int)DataScope.Organization
        });
        (await withoutMarker.ApplyFilterAsync(plain)).Should().BeEmpty();
        (await withoutMarker.ApplyOrganizationFilterAsync(plain)).Should().BeEmpty();
    }

    [Fact]
    public async Task OrganizationAndSub_scope_without_roots_or_marker_is_denied()
    {
        var entity = new ScopedEntity { TenantId = "tenant-a", OrganizationId = OrganizationId };
        var query = new[] { entity }.AsQueryable();

        var withoutRoots = CreateFilter(new TestCurrentUser
        {
            IsAuthenticated = true,
            Id = UserId.ToString(),
            TenantId = "tenant-a",
            OrganizationIds = Array.Empty<Guid>(),
            DataScopeValue = (int)DataScope.OrganizationAndSub
        });
        (await withoutRoots.ApplyFilterAsync(query)).Should().BeEmpty();

        var withoutMarker = CreateFilter(new TestCurrentUser
        {
            IsAuthenticated = true,
            Id = UserId.ToString(),
            TenantId = "tenant-a",
            OrganizationIds = new[] { OrganizationId },
            DataScopeValue = (int)DataScope.OrganizationAndSub
        });
        (await withoutMarker.ApplyFilterAsync(new[] { new PlainEntity() }.AsQueryable())).Should().BeEmpty();
    }

    [Fact]
    public async Task Tenant_scoped_entity_without_tenant_id_is_denied()
    {
        var filter = CreateFilter(new TestCurrentUser
        {
            IsAuthenticated = true,
            Id = UserId.ToString(),
            TenantId = string.Empty,
            DataScopeValue = (int)DataScope.Tenant
        });
        var query = new[] { new ScopedEntity { TenantId = "tenant-a" } }.AsQueryable();

        (await filter.ApplyFilterAsync(query)).Should().BeEmpty();
        (await filter.ApplyTenantFilterAsync(query)).Should().BeEmpty();
    }

    [Fact]
    public async Task Unspecified_scope_zero_keeps_tenant_scoped_default()
    {
        var filter = CreateFilter(new TestCurrentUser
        {
            IsAuthenticated = true,
            Id = UserId.ToString(),
            TenantId = "tenant-a",
            DataScopeValue = 0
        });
        var mine = new ScopedEntity { TenantId = "tenant-a" };
        var foreign = new ScopedEntity { TenantId = "tenant-b" };

        var result = await filter.ApplyFilterAsync(new[] { mine, foreign }.AsQueryable());

        result.Should().ContainSingle().Which.Should().BeSameAs(mine);
    }

    [Fact]
    public async Task Unknown_scope_value_is_denied()
    {
        var filter = CreateFilter(new TestCurrentUser
        {
            IsAuthenticated = true,
            Id = UserId.ToString(),
            TenantId = "tenant-a",
            DataScopeValue = 99
        });
        var query = new[] { new ScopedEntity { TenantId = "tenant-a" } }.AsQueryable();

        (await filter.ApplyFilterAsync(query)).Should().BeEmpty();
    }

    private static DataPermissionFilter CreateFilter(TestCurrentUser user)
        => new(user, new DataFilterState());

    private sealed class PlainEntity
    {
        public string Name { get; set; } = string.Empty;
    }

    private sealed class ScopedEntity : IMustHaveTenant, IHasCreator, IMayHaveOrganization
    {
        public string TenantId { get; set; } = string.Empty;
        public Guid? CreatorId { get; set; }
        public Guid? OrganizationId { get; set; }
    }

    private sealed class TestCurrentUser : ICurrentUser
    {
        public string Id { get; init; } = string.Empty;
        public string UserName { get; init; } = string.Empty;
        public bool IsAuthenticated { get; init; }
        public string TenantId { get; init; } = string.Empty;
        public string[] Roles { get; init; } = Array.Empty<string>();
        public Guid? OrganizationId { get; init; }
        public IReadOnlyList<Guid> OrganizationIds { get; init; } = Array.Empty<Guid>();
        public int DataScopeValue { get; init; }
        public bool IsSuperAdmin { get; init; }
        public string FindClaimValue(string claimType) => string.Empty;
        public string[] FindClaimValues(string claimType) => Array.Empty<string>();
        public bool IsInRole(string roleName) => false;
        public bool IsInOrganization(Guid orgId) => OrganizationIds.Contains(orgId);
    }
}
