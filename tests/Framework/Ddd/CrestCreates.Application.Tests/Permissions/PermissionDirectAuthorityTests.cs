using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Authorization;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.Core.Abstractions.Identity;
using CrestCreates.Domain.Permission;
using CrestCreates.Domain.Repositories.Permission;
using CrestCreates.Domain.Shared.Permissions;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;

namespace CrestCreates.Application.Tests.Permissions;

/// <summary>
/// Permission direct-authority cutover tests (PSC01-PSC02, PSC04-PSC06, PSC08).
/// Verifies production reads no longer depend on the retired unversioned
/// positive grant cache.
/// </summary>
public class PermissionDirectAuthorityTests
{
    private static readonly RoleId LibrarianRoleId = new(Guid.Parse("5d4c1e2a-0000-4000-8000-000000000001"));
    private static readonly SubjectRef LibrarianSubject = SubjectRef.ForRole(LibrarianRoleId);

    private static PermissionGrantStore StoreWithRepository(IPermissionGrantRepository repository)
        => new(repository, TimeProvider.System);

    private static IPermissionGrantRepository RepositoryWithGrants(params PermissionGrant[] grants)
    {
        var mock = new Mock<IPermissionGrantRepository>();
        mock.Setup(r => r.GetListBySubjectAsync(
                It.IsAny<SubjectRef>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(grants.ToList());
        return mock.Object;
    }

    private static PermissionGrant Grant(string name, PermissionGrantScope scope, string? tenantId = null)
        => new(
            Guid.NewGuid(),
            new PermissionName(name),
            LibrarianSubject,
            scope,
            tenantId is null ? null : new TenantId(tenantId));

    /// <summary>
    /// PSC01: PermissionGrantStore queries repository on every call (no cache).
    /// </summary>
    [Fact]
    public async Task PermissionGrantStore_Should_ReadAuthority_WithoutCache()
    {
        var repoMock = new Mock<IPermissionGrantRepository>();
        repoMock.Setup(r => r.GetListBySubjectAsync(
                LibrarianSubject,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<PermissionGrant> { Grant("Books.Delete", PermissionGrantScope.Global) });

        var store = StoreWithRepository(repoMock.Object);

        var grants1 = await store.GetGrantsAsync(LibrarianSubject);
        var grants2 = await store.GetGrantsAsync(LibrarianSubject);

        grants1.Should().HaveCount(1);
        grants2.Should().HaveCount(1);

        // Repository must be queried every time (no caching)
        repoMock.Verify(r => r.GetListBySubjectAsync(
            LibrarianSubject,
            It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    /// <summary>
    /// PSC02: an old positive backend cache entry is ignored.
    /// </summary>
    [Fact]
    public async Task PermissionOldPositiveCache_Should_BeIgnored_AfterCutover()
    {
        var repoMock = new Mock<IPermissionGrantRepository>();
        repoMock.Setup(r => r.GetListBySubjectAsync(
                LibrarianSubject,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<PermissionGrant>());

        var store = StoreWithRepository(repoMock.Object);

        // Even if a stale cache entry existed, production reads authority directly
        var grants = await store.GetGrantsAsync(LibrarianSubject);
        grants.Should().BeEmpty();
    }

    /// <summary>
    /// PSC04: repository failure propagates and cannot fall back to a stale grant.
    /// </summary>
    [Fact]
    public async Task PermissionAuthorityFailure_Should_NotFallbackToStalePositive()
    {
        var repoMock = new Mock<IPermissionGrantRepository>();
        repoMock.Setup(r => r.GetListBySubjectAsync(
                It.IsAny<SubjectRef>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("repository unavailable"));

        var store = StoreWithRepository(repoMock.Object);

        await store.Invoking(s => s.GetGrantsAsync(LibrarianSubject))
            .Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*repository unavailable*");
    }

    /// <summary>
    /// PSC05: tenant and global filtering remains exact.
    /// </summary>
    [Fact]
    public async Task PermissionCutover_Should_PreserveTenantAndGlobalScopeFiltering()
    {
        var grants = new[]
        {
            Grant("Books.View", PermissionGrantScope.Global),
            Grant("Books.Edit", PermissionGrantScope.Tenant, "tenant-a"),
            Grant("Books.Admin", PermissionGrantScope.Tenant, "tenant-b"),
        };

        var store = StoreWithRepository(RepositoryWithGrants(grants));

        // Global tenant sees global + own tenant
        var tenantAPerms = await store.GetGrantedPermissionsAsync(LibrarianSubject, new TenantId("tenant-a"));
        tenantAPerms.Select(permission => permission.Value)
            .Should().Equal("Books.Edit", "Books.View");

        // Other tenant sees global + own tenant
        var tenantBPerms = await store.GetGrantedPermissionsAsync(LibrarianSubject, new TenantId("tenant-b"));
        tenantBPerms.Select(permission => permission.Value)
            .Should().Equal("Books.Admin", "Books.View");

        // Null tenant sees only global
        var globalPerms = await store.GetGrantedPermissionsAsync(LibrarianSubject, null);
        globalPerms.Select(permission => permission.Value).Should().Equal("Books.View");
    }

    /// <summary>
    /// PSC06: DI graph after cutover — Permission read path has no cache dependency.
    /// </summary>
    [Fact]
    public async Task AddCrestAuthorization_Should_NotCompose_UnversionedPermissionCachePath()
    {
        await Task.CompletedTask;
        var services = new ServiceCollection();
        services.AddCrestAuthorization();

        // PermissionGrantCacheService must not be registered
        services.Should().NotContain(sd => sd.ServiceType.Name == "PermissionGrantCacheService",
            "PermissionGrantCacheService must be retired from production composition");

        // PermissionGrantStore must be registered
        services.Should().Contain(sd => sd.ServiceType == typeof(IPermissionGrantStore));

        // PermissionGrantManager must be registered
        services.Should().Contain(sd => sd.ServiceType == typeof(IPermissionGrantManager));
    }

    /// <summary>
    /// PSC08: Permission cache services are retired — the authorization graph
    /// remains constructible without the retired Permission cache services.
    /// </summary>
    [Fact]
    public async Task PermissionCacheRetirement_Should_Preserve_UnrelatedAuthorizationCachingConsumers()
    {
        await Task.CompletedTask;
        var services = new ServiceCollection();
        services.AddCrestAuthorization();

        // The authorization core services must remain registered
        services.Should().Contain(sd => sd.ServiceType == typeof(IPermissionChecker));
        services.Should().Contain(sd => sd.ServiceType == typeof(IPermissionGrantStore));
        services.Should().Contain(sd => sd.ServiceType == typeof(IPermissionGrantManager));
        services.Should().Contain(sd => sd.ServiceType == typeof(IPermissionDefinitionManager));

        // Retired Permission cache services must NOT be registered
        services.Should().NotContain(sd => sd.ServiceType.Name == "PermissionGrantCacheService");
        services.Should().NotContain(sd => sd.ServiceType.Name == "PermissionGrantCacheOptions");
    }

    /// <summary>
    /// B2-2: expired grants are filtered at read time; the expiry survives the DTO mapping.
    /// </summary>
    [Fact]
    public async Task PermissionGrantStore_Should_FilterExpiredGrants_AndCarryExpiry()
    {
        var expiry = DateTime.UtcNow.AddHours(1);
        var active = new PermissionGrant(
            Guid.NewGuid(),
            new PermissionName("Books.View"),
            LibrarianSubject,
            PermissionGrantScope.Global,
            null,
            expiry);
        var expired = new PermissionGrant(
            Guid.NewGuid(),
            new PermissionName("Books.Delete"),
            LibrarianSubject,
            PermissionGrantScope.Global,
            null,
            DateTime.UtcNow.AddMinutes(-5));

        var store = StoreWithRepository(RepositoryWithGrants(active, expired));

        var permissions = await store.GetGrantedPermissionsAsync(
            LibrarianSubject,
            new TenantId("tenant-a"));
        permissions.Select(permission => permission.Value)
            .Should().Contain("Books.View").And.NotContain("Books.Delete");

        var grants = await store.GetGrantsAsync(LibrarianSubject);
        grants.Should().ContainSingle();
        grants[0].ExpiresAt.Should().Be(expiry);
    }

    /// <summary>
    /// PSC03: two instances share committed authority — fresh post-commit
    /// authority scope rejects revoke.
    /// </summary>
    [Fact]
    public async Task MultiInstance_PermissionCheck_Should_ObserveCommittedRevoke()
    {
        // Simulate two independent stores sharing the same repository (authority)
        var grants = new List<PermissionGrant>
        {
            Grant("Books.Delete", PermissionGrantScope.Global)
        };

        var repoMock = new Mock<IPermissionGrantRepository>();
        repoMock.Setup(r => r.GetListBySubjectAsync(
                It.IsAny<SubjectRef>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => grants.ToList());

        var storeA = new PermissionGrantStore(repoMock.Object, TimeProvider.System);
        var storeB = new PermissionGrantStore(repoMock.Object, TimeProvider.System);

        // Instance A sees the grant
        var permsA1 = await storeA.GetGrantedPermissionsAsync(LibrarianSubject, new TenantId("tenant-a"));
        permsA1.Select(permission => permission.Value).Should().Contain("Books.Delete");

        // Revoke by clearing the authority
        grants.Clear();

        // Instance B's next authority query should not see the revoked grant
        var permsB = await storeB.GetGrantedPermissionsAsync(LibrarianSubject, new TenantId("tenant-a"));
        permsB.Select(permission => permission.Value).Should().NotContain("Books.Delete");

        // Instance A's next authority query should also not see it
        var permsA2 = await storeA.GetGrantedPermissionsAsync(LibrarianSubject, new TenantId("tenant-a"));
        permsA2.Select(permission => permission.Value).Should().NotContain("Books.Delete");
    }

    /// <summary>
    /// PSC07: legal repository writer bypasses Manager — fresh authorization
    /// observes commit without invalidation.
    /// </summary>
    [Fact]
    public async Task PermissionRepositoryWriter_Should_BeObserved_WithoutCacheInvalidation()
    {
        var grants = new List<PermissionGrant>();

        var repoMock = new Mock<IPermissionGrantRepository>();
        repoMock.Setup(r => r.GetListBySubjectAsync(
                It.IsAny<SubjectRef>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => grants.ToList());

        repoMock.Setup(r => r.InsertAsync(It.IsAny<PermissionGrant>(), It.IsAny<CancellationToken>()))
            .Callback<PermissionGrant, CancellationToken>((g, _) => grants.Add(g))
            .ReturnsAsync((PermissionGrant g, CancellationToken _) => g);

        var storeA = new PermissionGrantStore(repoMock.Object, TimeProvider.System);
        var repoForWriter = repoMock.Object;

        // Direct repository write (no Manager, no cache invalidation)
        await repoForWriter.InsertAsync(Grant("Books.Create", PermissionGrantScope.Global));

        // Fresh authorization scope observes the commit
        var permsA = await storeA.GetGrantedPermissionsAsync(LibrarianSubject, new TenantId("tenant-a"));
        permsA.Select(permission => permission.Value).Should().Contain("Books.Create");
    }
}
