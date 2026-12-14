using System;
using System.Collections.Generic;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.Core.Abstractions.Identity;
using CrestCreates.Caching;
using CrestCreates.Caching.Abstractions;
using CrestCreates.Data.EFCore.Repositories;
using CrestCreates.DbContextProvider.Abstract;
using CrestCreates.Domain.DataFilter;
using CrestCreates.Domain.Permission;
using CrestCreates.Domain.Repositories.Permission;
using CrestCreates.Domain.Shared.Permissions;
using FluentAssertions;
using CrestCreates.MultiTenancy.Abstract;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace CrestCreates.IntegrationTests;

/// <summary>
/// Real PostgreSQL/EF Core coverage for the direct-authority permission
/// cutover. Independent service scopes represent independent application
/// instances while sharing only the committed database authority.
/// </summary>
public sealed class PermissionCacheConsistencyIntegrationTests
    : IClassFixture<EnterpriseManagementWebApplicationFactory>
{
    private readonly EnterpriseManagementWebApplicationFactory _factory;

    public PermissionCacheConsistencyIntegrationTests(EnterpriseManagementWebApplicationFactory factory)
    {
        _factory = factory;
        _ = _factory.CreateClient();
        _factory.EnsureSeedCompleteAsync().GetAwaiter().GetResult();
    }

    [Fact]
    public async Task CommittedRevoke_Should_BeObservedByIndependentPermissionScopes()
    {
        var subject = SubjectRef.ForRole(new RoleId(Guid.NewGuid()));
        var permissionName = new PermissionName($"Tests.Permission.{Guid.NewGuid():N}");
        await InsertThroughRepositoryAsync(Grant(permissionName, subject));

        using var instanceA = _factory.Services.CreateScope();
        var storeA = instanceA.ServiceProvider.GetRequiredService<IPermissionGrantStore>();
        (await storeA.GetGrantedPermissionsAsync(subject, null))
            .Should().Contain(permissionName);

        using (var writer = _factory.Services.CreateScope())
        {
            var repository = writer.ServiceProvider.GetRequiredService<IPermissionGrantRepository>();
            var persisted = await repository.FindAsync(
                permissionName,
                subject,
                PermissionGrantScope.Global,
                null);
            persisted.Should().NotBeNull();
            await repository.DeleteAsync(persisted!);
        }

        using var instanceB = _factory.Services.CreateScope();
        var storeB = instanceB.ServiceProvider.GetRequiredService<IPermissionGrantStore>();
        (await storeB.GetGrantedPermissionsAsync(subject, null))
            .Should().NotContain(permissionName);
        (await storeA.GetGrantedPermissionsAsync(subject, null))
            .Should().NotContain(permissionName);
    }

    [Fact]
    public async Task DirectRepositoryCommit_Should_BeObservedWithoutCacheInvalidation()
    {
        var subject = SubjectRef.ForRole(new RoleId(Guid.NewGuid()));
        var permissionName = new PermissionName($"Tests.Permission.{Guid.NewGuid():N}");

        using var reader = _factory.Services.CreateScope();
        var store = reader.ServiceProvider.GetRequiredService<IPermissionGrantStore>();
        (await store.GetGrantedPermissionsAsync(subject, null))
            .Should().NotContain(permissionName);

        await InsertThroughRepositoryAsync(Grant(permissionName, subject));

        (await store.GetGrantedPermissionsAsync(subject, null))
            .Should().Contain(permissionName);
    }

    [Fact]
    public async Task RetiredPositiveCacheEntry_Should_NotAuthorizeMissingAuthorityGrant()
    {
        var subject = SubjectRef.ForRole(new RoleId(Guid.NewGuid()));
        var permissionName = new PermissionName($"Tests.Permission.{Guid.NewGuid():N}");

        using (var cacheScope = _factory.Services.CreateScope())
        {
            var cache = cacheScope.ServiceProvider.GetRequiredService<ICrestCacheService>();
            await cache.SetAsync(
                "Authorization.PermissionGrant",
                new List<PermissionGrantInfo>
                {
                    new()
                    {
                        PermissionName = permissionName,
                        Subject = subject,
                        Scope = PermissionGrantScope.Global
                    }
                },
                subject.CanonicalKey);
        }

        using var authorityScope = _factory.Services.CreateScope();
        var store = authorityScope.ServiceProvider.GetRequiredService<IPermissionGrantStore>();
        (await store.GetGrantedPermissionsAsync(subject, null))
            .Should().NotContain(permissionName);
    }

    [Fact]
    public async Task TenantAndGlobalGrants_Should_PreserveExactEfScopeFiltering()
    {
        var subject = SubjectRef.ForRole(new RoleId(Guid.NewGuid()));
        var globalPermission = new PermissionName($"Tests.Permission.Global.{Guid.NewGuid():N}");
        var tenantPermission = new PermissionName($"Tests.Permission.Tenant.{Guid.NewGuid():N}");

        await InsertThroughRepositoryAsync(Grant(
            globalPermission,
            subject,
            PermissionGrantScope.Global,
            tenantId: null));
        await InsertThroughRepositoryAsync(Grant(
            tenantPermission,
            subject,
            PermissionGrantScope.Tenant,
            tenantId: new TenantId("tenant-a")));

        using var scope = _factory.Services.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IPermissionGrantStore>();

        (await store.GetGrantedPermissionsAsync(
                subject,
                tenantId: new TenantId("tenant-a")))
            .Should().BeEquivalentTo(new[] { globalPermission, tenantPermission });
        (await store.GetGrantedPermissionsAsync(
                subject,
                tenantId: new TenantId("tenant-b")))
            .Should().Equal(globalPermission);
        (await store.GetGrantedPermissionsAsync(
                subject,
                tenantId: null))
            .Should().Equal(globalPermission);
    }

    [Fact]
    public async Task PermissionCacheBackendFailure_Should_NotAffectDirectEfAuthority()
    {
        var subject = SubjectRef.ForRole(new RoleId(Guid.NewGuid()));
        var permissionName = new PermissionName($"Tests.Permission.CacheFailure.{Guid.NewGuid():N}");
        await InsertThroughRepositoryAsync(Grant(permissionName, subject));

        using var failingCacheFactory = _factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<ICrestCacheService>();
                services.AddSingleton<ICrestCacheService>(sp =>
                    new PermissionPrefixThrowingCacheService(
                        new CrestCacheService(
                            sp.GetRequiredService<ICrestCache>(),
                            sp.GetRequiredService<ICrestCacheKeyGenerator>())));
            }));

        using var scope = failingCacheFactory.Services.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IPermissionGrantStore>();

        (await store.GetGrantedPermissionsAsync(subject, null))
            .Should().Contain(permissionName,
                "the retired Permission cache must not participate in the direct EF authority read path");
    }

    [Fact]
    public async Task PermissionRepositoryFailure_Should_FailClosedWithoutStaleCacheFallback()
    {
        var subject = SubjectRef.ForRole(new RoleId(Guid.NewGuid()));
        var permissionName = new PermissionName($"Tests.Permission.RepositoryFailure.{Guid.NewGuid():N}");

        var throwSwitch = new ThrowingPermissionGrantSwitch();
        using var failingRepositoryFactory = _factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton(throwSwitch);
                services.RemoveAll<IPermissionGrantRepository>();
                services.AddScoped<IPermissionGrantRepository>(sp => new ThrowingPermissionGrantRepository(
                    sp.GetRequiredService<IDataBaseContext>(),
                    sp.GetRequiredService<ICurrentTenant>(),
                    sp.GetRequiredService<DataFilterState>(),
                    throwSwitch));
            }));

        // The host starts (and seeds) through the real read path first; only the scenario
        // under test arms the injected failure.
        _ = failingRepositoryFactory.Services;
        throwSwitch.Armed = true;

        using (var cacheScope = failingRepositoryFactory.Services.CreateScope())
        {
            var cache = cacheScope.ServiceProvider.GetRequiredService<ICrestCacheService>();
            await cache.SetAsync(
                "Authorization.PermissionGrant",
                new List<PermissionGrantInfo>
                {
                    new()
                    {
                        PermissionName = permissionName,
                        Subject = subject,
                        Scope = PermissionGrantScope.Global
                    }
                },
                subject.CanonicalKey);
        }

        using var authorityScope = failingRepositoryFactory.Services.CreateScope();
        var store = authorityScope.ServiceProvider.GetRequiredService<IPermissionGrantStore>();

        await store.Invoking(value =>
                value.GetGrantedPermissionsAsync(subject, null))
            .Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*injected EF permission repository read failure*");
    }

    [Fact]
    public async Task ForgedSuperAdminClaim_Should_NotAdmitOrBypassRepositoryBackedAuthorization()
    {
        var throwSwitch = new ThrowingPermissionGrantSwitch();
        using var failingRepositoryFactory = _factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton(throwSwitch);
                services.RemoveAll<IPermissionGrantRepository>();
                services.AddScoped<IPermissionGrantRepository>(sp => new ThrowingPermissionGrantRepository(
                    sp.GetRequiredService<IDataBaseContext>(),
                    sp.GetRequiredService<ICurrentTenant>(),
                    sp.GetRequiredService<DataFilterState>(),
                    throwSwitch));
            }));

        _ = failingRepositoryFactory.Services;
        throwSwitch.Armed = true;

        using var scope = failingRepositoryFactory.Services.CreateScope();
        var principalAccessor = scope.ServiceProvider.GetRequiredService<ICurrentPrincipalAccessor>();
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, $"super-{Guid.NewGuid():N}"),
            new Claim("is_super_admin", "true")
        ], authenticationType: "phase9d-test"));

        ExecutionFrameResolution resolution;
        using (principalAccessor.Change(principal))
        {
            resolution = await scope.ServiceProvider
                .GetRequiredService<IExecutionFrameResolver>()
                .ResolveAsync(ExecutionFrameResolutionContext.Default);
        }

        resolution.Succeeded.Should().BeFalse(
            "a token claim cannot prove a directory identity; admission fails closed without an active identity record");
        resolution.Rejection.Should().Be(ExecutionFrameRejection.IdentityNotActive);

        var checker = scope.ServiceProvider.GetRequiredService<IPermissionChecker>();
        (await checker.IsGrantedAsync(new PermissionName($"Tests.Permission.SuperAdmin.{Guid.NewGuid():N}")))
            .Should().BeFalse(
                "a forged is_super_admin claim must not bypass repository-backed authorization nor read the directory");
    }

    private async Task InsertThroughRepositoryAsync(PermissionGrant grant)
    {
        using var writer = _factory.Services.CreateScope();
        var repository = writer.ServiceProvider.GetRequiredService<IPermissionGrantRepository>();
        await repository.InsertAsync(grant);
    }

    private static PermissionGrant Grant(PermissionName permissionName, SubjectRef subject)
        => Grant(permissionName, subject, PermissionGrantScope.Global, tenantId: null);

    private static PermissionGrant Grant(
        PermissionName permissionName,
        SubjectRef subject,
        PermissionGrantScope scope,
        TenantId? tenantId)
        => new(
            Guid.NewGuid(),
            permissionName,
            subject,
            scope,
            tenantId);

    private sealed class ThrowingPermissionGrantSwitch
    {
        public bool Armed { get; set; }
    }

    private sealed class ThrowingPermissionGrantRepository
        : PermissionGrantRepository, IPermissionGrantRepository
    {
        private readonly ThrowingPermissionGrantSwitch _switch;

        public ThrowingPermissionGrantRepository(
            IDataBaseContext dbContext,
            ICurrentTenant currentTenant,
            DataFilterState dataFilterState,
            ThrowingPermissionGrantSwitch @switch)
            : base(dbContext, currentTenant, dataFilterState)
        {
            _switch = @switch;
        }

        Task<List<PermissionGrant>> IPermissionGrantRepository.GetListBySubjectAsync(
            SubjectRef subject,
            CancellationToken cancellationToken)
            => _switch.Armed
                ? throw new InvalidOperationException("injected EF permission repository read failure")
                : base.GetListBySubjectAsync(subject, cancellationToken);
    }

    private sealed class PermissionPrefixThrowingCacheService : ICrestCacheService
    {
        private const string PermissionPrefix = "Authorization.PermissionGrant";
        private readonly ICrestCacheService _inner;

        public PermissionPrefixThrowingCacheService(ICrestCacheService inner)
        {
            _inner = inner;
        }

        public Task<T?> GetAsync<T>(string prefix, params object[] parts)
        {
            RejectPermissionPrefix(prefix);
            return _inner.GetAsync<T>(prefix, parts);
        }

        public Task<T?> GetAsync<T>(string prefix, string? tenantId, params object[] parts)
        {
            RejectPermissionPrefix(prefix);
            return _inner.GetAsync<T>(prefix, tenantId, parts);
        }

        public Task SetAsync<T>(string prefix, T value, params object[] parts)
        {
            RejectPermissionPrefix(prefix);
            return _inner.SetAsync(prefix, value, parts);
        }

        public Task SetAsync<T>(string prefix, T value, TimeSpan expiration, params object[] parts)
        {
            RejectPermissionPrefix(prefix);
            return _inner.SetAsync(prefix, value, expiration, parts);
        }

        public Task SetAsync<T>(string prefix, string? tenantId, T value, params object[] parts)
        {
            RejectPermissionPrefix(prefix);
            return _inner.SetAsync(prefix, tenantId, value, parts);
        }

        public Task SetAsync<T>(string prefix, string? tenantId, T value, TimeSpan expiration, params object[] parts)
        {
            RejectPermissionPrefix(prefix);
            return _inner.SetAsync(prefix, tenantId, value, expiration, parts);
        }

        public Task RemoveAsync(string prefix, params object[] parts)
        {
            RejectPermissionPrefix(prefix);
            return _inner.RemoveAsync(prefix, parts);
        }

        public Task RemoveByPatternAsync(string pattern)
        {
            RejectPermissionPrefix(pattern);
            return _inner.RemoveByPatternAsync(pattern);
        }

        public Task ClearAsync() => _inner.ClearAsync();

        public Task<bool> ExistsAsync(string prefix, params object[] parts)
        {
            RejectPermissionPrefix(prefix);
            return _inner.ExistsAsync(prefix, parts);
        }

        private static void RejectPermissionPrefix(string value)
        {
            if (value.Contains(PermissionPrefix, StringComparison.Ordinal))
                throw new InvalidOperationException("injected Permission cache backend failure");
        }
    }
}
