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
using CrestCreates.MultiTenancy.Abstract;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace CrestCreates.Application.Tests.Permissions;

public class PermissionGrantManagerTests
{
    private readonly Mock<IPermissionGrantRepository> _permissionGrantRepositoryMock;
    private readonly Mock<IPermissionGrantStore> _permissionGrantStoreMock;
    private readonly PermissionEvaluationCache _evaluationCache;
    private readonly PermissionGrantManager _permissionGrantManager;

    public PermissionGrantManagerTests()
    {
        _permissionGrantRepositoryMock = new Mock<IPermissionGrantRepository>();
        _permissionGrantStoreMock = new Mock<IPermissionGrantStore>();

        var currentTenantMock = new Mock<ICurrentTenant>();
        currentTenantMock.Setup(t => t.Id).Returns("test-tenant");

        var currentUserMock = new Mock<ICurrentUser>();
        currentUserMock.Setup(u => u.IsSuperAdmin).Returns(true);

        var tenantProviderMock = new Mock<ITenantProvider>();

        var scopeValidator = new TenantPermissionScopeValidator(
            currentTenantMock.Object,
            currentUserMock.Object,
            tenantProviderMock.Object,
            Mock.Of<ILogger<TenantPermissionScopeValidator>>());

        _evaluationCache = new PermissionEvaluationCache();
        _permissionGrantManager = new PermissionGrantManager(
            _permissionGrantRepositoryMock.Object,
            _permissionGrantStoreMock.Object,
            scopeValidator,
            PermissionKernelTestDefinitions.CreateDefault(),
            Mock.Of<IPermissionGrantAuditSink>(),
            currentUserMock.Object,
            TimeProvider.System,
            _evaluationCache);
    }

    [Fact]
    public async Task GrantAsync_WhenGrantDoesNotExist_InsertsGrant()
    {
        var input = new PermissionGrantInfo
        {
            PermissionName = new PermissionName("Books.View"),
            Subject = SubjectRef.ForUser("user-1"),
            Scope = PermissionGrantScope.Global
        };

        _permissionGrantRepositoryMock
            .Setup(repository => repository.FindAsync(
                input.PermissionName,
                input.Subject,
                input.Scope,
                input.TenantId,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((PermissionGrant?)null);
        _permissionGrantRepositoryMock
            .Setup(repository => repository.InsertAsync(It.IsAny<PermissionGrant>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((PermissionGrant grant, CancellationToken _) => grant);

        await _permissionGrantManager.GrantAsync(input);

        _permissionGrantRepositoryMock.Verify(
            repository => repository.InsertAsync(
                It.Is<PermissionGrant>(grant =>
                    grant.PermissionName == "Books.View" &&
                    grant.ProviderType == PermissionGrantProviderType.User &&
                    grant.ProviderKey == "user-1" &&
                    grant.Scope == PermissionGrantScope.Global &&
                    grant.TenantId == null),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task GrantAsync_WithTenantScopeAndMissingTenantId_IsRejectedBeforeRepositoryAccess()
    {
        var input = new PermissionGrantInfo
        {
            PermissionName = new PermissionName("Books.View"),
            Subject = SubjectRef.ForUser("user-1"),
            Scope = PermissionGrantScope.Tenant
        };

        var action = async () => await _permissionGrantManager.GrantAsync(input);

        await action.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*权限授予被拒绝*");
        _permissionGrantRepositoryMock.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task GetEffectivePermissionsAsync_WithUserAndRoleGrants_ReturnsDistinctUnion()
    {
        var roleId = new RoleId(Guid.NewGuid());

        _permissionGrantStoreMock
            .Setup(store => store.GetGrantsAsync(
                SubjectRef.ForUser("user-1"),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { GrantInfo("Books.View") });

        _permissionGrantStoreMock
            .Setup(store => store.GetGrantsAsync(
                SubjectRef.ForRole(roleId),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[]
            {
                GrantInfo("Books.Edit"),
                GrantInfo("Books.View", scope: PermissionGrantScope.Tenant, tenantId: new TenantId("tenant-1")),
                GrantInfo("Books.Delete", scope: PermissionGrantScope.Tenant, tenantId: new TenantId("tenant-2"))
            });

        var result = await _permissionGrantManager.GetEffectivePermissionsAsync(
            new SubjectId("user-1"),
            new[] { roleId, roleId },
            new TenantId("tenant-1"));

        result.Select(permission => permission.Value).Should().Equal("Books.Edit", "Books.View");
        _permissionGrantStoreMock.Verify(
            store => store.GetGrantsAsync(
                SubjectRef.ForRole(roleId),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task GetEffectivePermissionsAsync_WithAuthenticationProvider_DoesNotReadIdentityGrants()
    {
        var providerRoleKey = new ProviderRoleKey("CustomerApiKey", "CustomerPortal.ApiKey");

        _permissionGrantStoreMock
            .Setup(store => store.GetGrantsAsync(
                SubjectRef.ForProviderRole(providerRoleKey),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { GrantInfo("CustomerPortal.Search") });

        var result = await _permissionGrantManager.GetEffectivePermissionsAsync(
            new SubjectId("customer-1"),
            new[] { providerRoleKey },
            new TenantId("tenant-1"));

        result.Select(permission => permission.Value).Should().Equal("CustomerPortal.Search");
        _permissionGrantStoreMock.Verify(
            store => store.GetGrantsAsync(
                It.Is<SubjectRef>(subject => subject.Kind == PermissionGrantProviderType.User),
                It.IsAny<CancellationToken>()),
            Times.Never);
        _permissionGrantStoreMock.Verify(
            store => store.GetGrantsAsync(
                It.Is<SubjectRef>(subject => subject.Kind == PermissionGrantProviderType.Role),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task GetEffectivePermissionsAsync_WithinEntryLifetime_ReusesDirectoryRead()
    {
        var store = new Mock<IPermissionGrantStore>();
        store
            .Setup(s => s.GetGrantsAsync(SubjectRef.ForUser("user-1"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { GrantInfo("Books.View") });
        var (manager, _) = CreateManager(
            currentTenantId: null,
            isSuperAdmin: false,
            store: store,
            evaluationCache: new PermissionEvaluationCache());

        var first = await manager.GetEffectivePermissionsAsync(
            new SubjectId("user-1"), Array.Empty<RoleId>(), null);
        var second = await manager.GetEffectivePermissionsAsync(
            new SubjectId("user-1"), Array.Empty<RoleId>(), null);

        first.Select(permission => permission.Value).Should().Equal("Books.View");
        second.Select(permission => permission.Value).Should().Equal("Books.View");
        store.Verify(
            s => s.GetGrantsAsync(SubjectRef.ForUser("user-1"), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task GetEffectivePermissionsAsync_SeparatesProviderRoleSetsContainingDelimiters()
    {
        var firstRole = new ProviderRoleKey("portal", "a");
        var secondRole = new ProviderRoleKey("portal", "b");
        var combinedRole = new ProviderRoleKey("portal", "a|portal:b");
        foreach (var role in new[] { firstRole, secondRole })
        {
            _permissionGrantStoreMock
                .Setup(store => store.GetGrantsAsync(SubjectRef.ForProviderRole(role), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new[] { GrantInfo("Books.View") });
        }
        _permissionGrantStoreMock
            .Setup(store => store.GetGrantsAsync(SubjectRef.ForProviderRole(combinedRole), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<PermissionGrantInfo>());

        var subject = new SubjectId("portal-user");
        var tenant = new TenantId("tenant-1");
        var allowed = await _permissionGrantManager.GetEffectivePermissionsAsync(subject, [firstRole, secondRole], tenant);
        var denied = await _permissionGrantManager.GetEffectivePermissionsAsync(subject, [combinedRole], tenant);

        allowed.Should().Equal(new PermissionName("Books.View"));
        denied.Should().BeEmpty();
    }

    [Fact]
    public async Task GetEffectivePermissionsAsync_ExcludesGrantsThatExpireDuringDirectoryRead()
    {
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var expiry = clock.GetUtcNow().UtcDateTime.AddSeconds(5);
        var store = new Mock<IPermissionGrantStore>();
        store.Setup(value => value.GetGrantsAsync(SubjectRef.ForUser("user-1"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                clock.Advance(TimeSpan.FromSeconds(5));
                return new[] { GrantInfo("Books.View", expiresAt: expiry) };
            });
        var (manager, _) = CreateManager(null, false, store: store, timeProvider: clock);

        var permissions = await manager.GetEffectivePermissionsAsync(new SubjectId("user-1"), Array.Empty<RoleId>(), null);

        permissions.Should().BeEmpty();
    }

    [Fact]
    public async Task GetEffectivePermissionsAsync_AfterEntryLifetime_ReReadsDirectory()
    {
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var store = new Mock<IPermissionGrantStore>();
        store
            .Setup(s => s.GetGrantsAsync(SubjectRef.ForUser("user-1"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { GrantInfo("Books.View") });
        var (manager, _) = CreateManager(
            currentTenantId: null,
            isSuperAdmin: false,
            store: store,
            evaluationCache: new PermissionEvaluationCache(),
            timeProvider: clock);

        await manager.GetEffectivePermissionsAsync(new SubjectId("user-1"), Array.Empty<RoleId>(), null);

        clock.Advance(PermissionEvaluationCache.DefaultEntryLifetime + TimeSpan.FromSeconds(1));

        await manager.GetEffectivePermissionsAsync(new SubjectId("user-1"), Array.Empty<RoleId>(), null);

        store.Verify(
            s => s.GetGrantsAsync(SubjectRef.ForUser("user-1"), It.IsAny<CancellationToken>()),
            Times.Exactly(2));
    }

    [Fact]
    public async Task GetEffectivePermissionsAsync_DoesNotServeCachedEntriesPastGrantExpiry()
    {
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var expiry = clock.GetUtcNow().UtcDateTime.AddSeconds(10);
        var grantActive = true;
        var store = new Mock<IPermissionGrantStore>();
        store
            .Setup(s => s.GetGrantsAsync(SubjectRef.ForUser("user-1"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => grantActive
                ? new[] { GrantInfo("Books.View", expiresAt: expiry) }
                : Array.Empty<PermissionGrantInfo>());
        var (manager, _) = CreateManager(
            currentTenantId: null,
            isSuperAdmin: false,
            store: store,
            evaluationCache: new PermissionEvaluationCache(),
            timeProvider: clock);

        var cached = await manager.GetEffectivePermissionsAsync(
            new SubjectId("user-1"), Array.Empty<RoleId>(), null);
        cached.Select(permission => permission.Value).Should().Equal("Books.View");

        // Past the grant expiry but still inside the default entry lifetime: the entry must not
        // outlive the nearest contributing grant expiry.
        clock.Advance(TimeSpan.FromSeconds(15));
        grantActive = false;

        var result = await manager.GetEffectivePermissionsAsync(
            new SubjectId("user-1"), Array.Empty<RoleId>(), null);

        result.Should().BeEmpty();
        store.Verify(
            s => s.GetGrantsAsync(SubjectRef.ForUser("user-1"), It.IsAny<CancellationToken>()),
            Times.Exactly(2));
    }

    [Fact]
    public async Task GetEffectivePermissionsAsync_WhenDirectoryStoreFails_PropagatesAndDoesNotCacheAllowance()
    {
        var store = new Mock<IPermissionGrantStore>();
        store
            .SetupSequence(s => s.GetGrantsAsync(SubjectRef.ForUser("user-1"), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("directory unavailable"))
            .ReturnsAsync(new[] { GrantInfo("Books.View") });
        var (manager, _) = CreateManager(
            currentTenantId: null,
            isSuperAdmin: false,
            store: store,
            evaluationCache: new PermissionEvaluationCache());

        var action = async () => await manager.GetEffectivePermissionsAsync(
            new SubjectId("user-1"), Array.Empty<RoleId>(), null);

        await action.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*directory unavailable*");

        var result = await manager.GetEffectivePermissionsAsync(
            new SubjectId("user-1"), Array.Empty<RoleId>(), null);

        result.Select(permission => permission.Value).Should().Equal("Books.View");
        store.Verify(
            s => s.GetGrantsAsync(SubjectRef.ForUser("user-1"), It.IsAny<CancellationToken>()),
            Times.Exactly(2));
    }

    [Fact]
    public async Task GrantAsync_InvalidatesCachedEffectivePermissions()
    {
        var store = new Mock<IPermissionGrantStore>();
        var granted = new List<PermissionGrantInfo>();
        store
            .Setup(s => s.GetGrantsAsync(SubjectRef.ForUser("user-1"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => granted.ToArray());
        var (manager, repository) = CreateManager(
            currentTenantId: null,
            isSuperAdmin: true,
            store: store,
            evaluationCache: new PermissionEvaluationCache());
        repository
            .Setup(r => r.FindAsync(
                It.IsAny<PermissionName>(),
                It.IsAny<SubjectRef>(),
                It.IsAny<PermissionGrantScope>(),
                It.IsAny<TenantId?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((PermissionGrant?)null);
        repository
            .Setup(r => r.InsertAsync(It.IsAny<PermissionGrant>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((PermissionGrant grant, CancellationToken _) => grant);

        (await manager.GetEffectivePermissionsAsync(new SubjectId("user-1"), Array.Empty<RoleId>(), null))
            .Should().BeEmpty();
        (await manager.GetEffectivePermissionsAsync(new SubjectId("user-1"), Array.Empty<RoleId>(), null))
            .Should().BeEmpty();

        granted.Add(GrantInfo("Books.View"));
        await manager.GrantAsync(new PermissionGrantInfo
        {
            PermissionName = new PermissionName("Books.View"),
            Subject = SubjectRef.ForUser("user-1"),
            Scope = PermissionGrantScope.Global
        });

        var result = await manager.GetEffectivePermissionsAsync(
            new SubjectId("user-1"), Array.Empty<RoleId>(), null);

        result.Select(permission => permission.Value).Should().Equal("Books.View");
        store.Verify(
            s => s.GetGrantsAsync(SubjectRef.ForUser("user-1"), It.IsAny<CancellationToken>()),
            Times.Exactly(2));
    }

    [Fact]
    public async Task RevokeAsync_InvalidatesCachedEffectivePermissions()
    {
        var store = new Mock<IPermissionGrantStore>();
        var granted = new List<PermissionGrantInfo> { GrantInfo("Books.View") };
        store
            .Setup(s => s.GetGrantsAsync(SubjectRef.ForUser("user-1"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => granted.ToArray());
        var (manager, repository) = CreateManager(
            currentTenantId: null,
            isSuperAdmin: true,
            store: store,
            evaluationCache: new PermissionEvaluationCache());
        var existing = new PermissionGrant(
            Guid.NewGuid(),
            new PermissionName("Books.View"),
            SubjectRef.ForUser("user-1"),
            PermissionGrantScope.Global);
        repository
            .Setup(r => r.FindAsync(
                It.IsAny<PermissionName>(),
                It.IsAny<SubjectRef>(),
                It.IsAny<PermissionGrantScope>(),
                It.IsAny<TenantId?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(existing);
        repository
            .Setup(r => r.DeleteAsync(It.IsAny<PermissionGrant>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var before = await manager.GetEffectivePermissionsAsync(
            new SubjectId("user-1"), Array.Empty<RoleId>(), null);
        before.Select(permission => permission.Value).Should().Equal("Books.View");

        granted.Clear();
        await manager.RevokeAsync(new PermissionGrantInfo
        {
            PermissionName = new PermissionName("Books.View"),
            Subject = SubjectRef.ForUser("user-1"),
            Scope = PermissionGrantScope.Global
        });

        var after = await manager.GetEffectivePermissionsAsync(
            new SubjectId("user-1"), Array.Empty<RoleId>(), null);

        after.Should().BeEmpty();
        store.Verify(
            s => s.GetGrantsAsync(SubjectRef.ForUser("user-1"), It.IsAny<CancellationToken>()),
            Times.Exactly(2));
    }

    [Fact]
    public async Task RevokeAsync_CrossTenant_IsRejectedBeforeRepositoryAccess()
    {
        var (manager, repository) = CreateManager(currentTenantId: "tenant-a", isSuperAdmin: false);
        var input = TenantGrant("tenant-b");

        var action = async () => await manager.RevokeAsync(input);

        await action.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*权限撤销被拒绝*");
        repository.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task RevokeAsync_GlobalScopeInTenantContext_IsRejectedBeforeRepositoryAccess()
    {
        var (manager, repository) = CreateManager(currentTenantId: "tenant-a", isSuperAdmin: false);
        var input = new PermissionGrantInfo
        {
            PermissionName = new PermissionName("Books.View"),
            Subject = SubjectRef.ForUser("user-1"),
            Scope = PermissionGrantScope.Global
        };

        var action = async () => await manager.RevokeAsync(input);

        await action.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*权限撤销被拒绝*");
        repository.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task RevokeAsync_WhenGrantDoesNotExist_IsIdempotentAndDoesNotDelete()
    {
        var (manager, repository) = CreateManager(currentTenantId: null, isSuperAdmin: false);
        repository
            .Setup(repository => repository.FindAsync(
                It.IsAny<PermissionName>(),
                It.IsAny<SubjectRef>(),
                It.IsAny<PermissionGrantScope>(),
                It.IsAny<TenantId?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((PermissionGrant?)null);

        await manager.RevokeAsync(TenantGrant("tenant-a"));
        await manager.RevokeAsync(TenantGrant("tenant-a"));

        repository.Verify(
            repository => repository.DeleteAsync(It.IsAny<PermissionGrant>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task RevokeAsync_WhenGrantExists_DeletesOnceAndSecondRevokeIsIdempotent()
    {
        var (manager, repository) = CreateManager(currentTenantId: null, isSuperAdmin: false);
        var grant = new PermissionGrant(
            Guid.NewGuid(),
            new PermissionName("Books.View"),
            SubjectRef.ForUser("user-1"),
            PermissionGrantScope.Tenant,
            new TenantId("tenant-a"));
        var remaining = new List<PermissionGrant> { grant };

        repository
            .Setup(repository => repository.FindAsync(
                It.IsAny<PermissionName>(),
                It.IsAny<SubjectRef>(),
                It.IsAny<PermissionGrantScope>(),
                It.IsAny<TenantId?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => remaining.FirstOrDefault());
        repository
            .Setup(repository => repository.DeleteAsync(It.IsAny<PermissionGrant>(), It.IsAny<CancellationToken>()))
            .Callback<PermissionGrant, CancellationToken>((deleted, _) => remaining.Remove(deleted))
            .Returns(Task.CompletedTask);

        await manager.RevokeAsync(TenantGrant("tenant-a"));
        await manager.RevokeAsync(TenantGrant("tenant-a"));

        repository.Verify(
            repository => repository.DeleteAsync(It.IsAny<PermissionGrant>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task GrantAsync_WithUndefinedPermission_RejectsWithoutTouchingRepository()
    {
        var input = new PermissionGrantInfo
        {
            PermissionName = new PermissionName("Undefined.Permission"),
            Subject = SubjectRef.ForUser("user-1"),
            Scope = PermissionGrantScope.Global
        };

        var action = async () => await _permissionGrantManager.GrantAsync(input);

        var exception = (await action.Should().ThrowAsync<PermissionGrantValidationException>()).Which;
        exception.Code.Should().Be(PermissionGrantValidationException.PermissionNotDefinedCode);
        _permissionGrantRepositoryMock.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task GrantAsync_WithHostOnlyPermission_TenantScope_Rejects()
    {
        var definitions = new Mock<IPermissionDefinitionManager>();
        definitions.Setup(d => d.Contains(It.IsAny<PermissionName>())).Returns(true);
        definitions
            .Setup(d => d.GetOrNull("Host.Settings"))
            .Returns(new PermissionDefinition("Host.Settings", assignableScopes: PermissionAssignableScopes.HostOnly));

        var (manager, repository) = CreateManager(
            currentTenantId: null,
            isSuperAdmin: true,
            definitions.Object);

        var input = new PermissionGrantInfo
        {
            PermissionName = new PermissionName("Host.Settings"),
            Subject = SubjectRef.ForUser("user-1"),
            Scope = PermissionGrantScope.Tenant,
            TenantId = new TenantId("tenant-a")
        };

        var action = async () => await manager.GrantAsync(input);

        var exception = (await action.Should().ThrowAsync<PermissionGrantValidationException>()).Which;
        exception.Code.Should().Be(PermissionGrantValidationException.ScopeNotAssignableCode);
        repository.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GrantAsync_WithInvalidExpiry_Rejects(bool nonUtc)
    {
        var expiry = nonUtc
            ? DateTime.SpecifyKind(DateTime.UtcNow.AddHours(1), DateTimeKind.Local)
            : DateTime.UtcNow.AddMinutes(-5);
        var input = new PermissionGrantInfo
        {
            PermissionName = new PermissionName("Books.View"),
            Subject = SubjectRef.ForUser("user-1"),
            Scope = PermissionGrantScope.Global,
            ExpiresAt = expiry
        };

        var action = async () => await _permissionGrantManager.GrantAsync(input);

        var exception = (await action.Should().ThrowAsync<PermissionGrantValidationException>()).Which;
        exception.Code.Should().Be(PermissionGrantValidationException.InvalidExpiryCode);
        _permissionGrantRepositoryMock.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task GrantAsync_WhenExistingGrantExpired_ReplacesExpiryInPlace()
    {
        var expired = new PermissionGrant(
            Guid.NewGuid(),
            new PermissionName("Books.View"),
            SubjectRef.ForUser("user-1"),
            PermissionGrantScope.Global,
            null,
            DateTime.UtcNow.AddMinutes(-10));
        var newExpiry = DateTime.UtcNow.AddHours(1);

        _permissionGrantRepositoryMock
            .Setup(repository => repository.FindAsync(
                It.IsAny<PermissionName>(),
                It.IsAny<SubjectRef>(),
                It.IsAny<PermissionGrantScope>(),
                It.IsAny<TenantId?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(expired);
        _permissionGrantRepositoryMock
            .Setup(repository => repository.UpdateAsync(It.IsAny<PermissionGrant>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((PermissionGrant grant, CancellationToken _) => grant);

        await _permissionGrantManager.GrantAsync(new PermissionGrantInfo
        {
            PermissionName = new PermissionName("Books.View"),
            Subject = SubjectRef.ForUser("user-1"),
            Scope = PermissionGrantScope.Global,
            ExpiresAt = newExpiry
        });

        expired.ExpiresAt.Should().Be(newExpiry);
        _permissionGrantRepositoryMock.Verify(
            repository => repository.UpdateAsync(expired, It.IsAny<CancellationToken>()),
            Times.Once);
        _permissionGrantRepositoryMock.Verify(
            repository => repository.InsertAsync(It.IsAny<PermissionGrant>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task GrantAsync_WhenGranted_EmitsGrantedAuditEvent()
    {
        PermissionGrantAuditEvent? recorded = null;
        var sink = new Mock<IPermissionGrantAuditSink>();
        sink
            .Setup(s => s.RecordAsync(It.IsAny<PermissionGrantAuditEvent>(), It.IsAny<CancellationToken>()))
            .Callback<PermissionGrantAuditEvent, CancellationToken>((auditEvent, _) => recorded = auditEvent)
            .Returns(Task.CompletedTask);

        var (manager, repository) = CreateManager(
            currentTenantId: null,
            isSuperAdmin: true,
            PermissionKernelTestDefinitions.CreateDefault(),
            sink.Object,
            actorUserId: "admin-1");
        repository
            .Setup(r => r.FindAsync(
                It.IsAny<PermissionName>(),
                It.IsAny<SubjectRef>(),
                It.IsAny<PermissionGrantScope>(),
                It.IsAny<TenantId?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((PermissionGrant?)null);
        repository
            .Setup(r => r.InsertAsync(It.IsAny<PermissionGrant>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((PermissionGrant grant, CancellationToken _) => grant);

        await manager.GrantAsync(new PermissionGrantInfo
        {
            PermissionName = new PermissionName("Books.View"),
            Subject = SubjectRef.ForUser("user-1"),
            Scope = PermissionGrantScope.Global
        });

        recorded.Should().NotBeNull();
        recorded!.EventType.Should().Be(PermissionGrantAuditEventType.Granted);
        recorded.PermissionName.Should().Be(new PermissionName("Books.View"));
        recorded.Subject.Should().Be(SubjectRef.ForUser("user-1"));
        recorded.ActorSubjectId.Should().Be(SubjectId.From("admin-1"));
        recorded.IsSuperAdminOverride.Should().BeTrue();
    }

    [Fact]
    public async Task RevokeAsync_WhenGrantExists_EmitsRevokedAuditEvent()
    {
        PermissionGrantAuditEvent? recorded = null;
        var sink = new Mock<IPermissionGrantAuditSink>();
        sink
            .Setup(s => s.RecordAsync(It.IsAny<PermissionGrantAuditEvent>(), It.IsAny<CancellationToken>()))
            .Callback<PermissionGrantAuditEvent, CancellationToken>((auditEvent, _) => recorded = auditEvent)
            .Returns(Task.CompletedTask);

        var (manager, repository) = CreateManager(
            currentTenantId: null,
            isSuperAdmin: true,
            PermissionKernelTestDefinitions.CreateDefault(),
            sink.Object);
        var existing = new PermissionGrant(
            Guid.NewGuid(),
            new PermissionName("Books.View"),
            SubjectRef.ForUser("user-1"),
            PermissionGrantScope.Global);
        repository
            .Setup(r => r.FindAsync(
                It.IsAny<PermissionName>(),
                It.IsAny<SubjectRef>(),
                It.IsAny<PermissionGrantScope>(),
                It.IsAny<TenantId?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(existing);
        repository
            .Setup(r => r.DeleteAsync(It.IsAny<PermissionGrant>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        await manager.RevokeAsync(new PermissionGrantInfo
        {
            PermissionName = new PermissionName("Books.View"),
            Subject = SubjectRef.ForUser("user-1"),
            Scope = PermissionGrantScope.Global
        });

        recorded.Should().NotBeNull();
        recorded!.EventType.Should().Be(PermissionGrantAuditEventType.Revoked);
    }

    private static (PermissionGrantManager Manager, Mock<IPermissionGrantRepository> Repository) CreateManager(
        string? currentTenantId,
        bool isSuperAdmin)
        => CreateManager(
            currentTenantId,
            isSuperAdmin,
            PermissionKernelTestDefinitions.CreateDefault(),
            Mock.Of<IPermissionGrantAuditSink>());

    private static (PermissionGrantManager Manager, Mock<IPermissionGrantRepository> Repository) CreateManager(
        string? currentTenantId,
        bool isSuperAdmin,
        IPermissionDefinitionManager? definitions = null,
        IPermissionGrantAuditSink? auditSink = null,
        string? actorUserId = null,
        Mock<IPermissionGrantStore>? store = null,
        PermissionEvaluationCache? evaluationCache = null,
        TimeProvider? timeProvider = null)
    {
        var repository = new Mock<IPermissionGrantRepository>();
        var currentTenant = new Mock<ICurrentTenant>();
        currentTenant.SetupGet(tenant => tenant.Id).Returns(currentTenantId);
        var currentUser = new Mock<ICurrentUser>();
        currentUser.SetupGet(user => user.IsSuperAdmin).Returns(isSuperAdmin);
        currentUser.SetupGet(user => user.Id).Returns(actorUserId!);
        var validator = new TenantPermissionScopeValidator(
            currentTenant.Object,
            currentUser.Object,
            new Mock<ITenantProvider>().Object,
            Mock.Of<ILogger<TenantPermissionScopeValidator>>());

        return (
            new PermissionGrantManager(
                repository.Object,
                store?.Object ?? new Mock<IPermissionGrantStore>().Object,
                validator,
                definitions ?? PermissionKernelTestDefinitions.CreateDefault(),
                auditSink ?? Mock.Of<IPermissionGrantAuditSink>(),
                currentUser.Object,
                timeProvider ?? TimeProvider.System,
                evaluationCache ?? new PermissionEvaluationCache()),
            repository);
    }

    private static PermissionGrantInfo GrantInfo(
        string permissionName,
        DateTime? expiresAt = null,
        PermissionGrantScope scope = PermissionGrantScope.Global,
        TenantId? tenantId = null)
        => new()
        {
            PermissionName = new PermissionName(permissionName),
            Subject = SubjectRef.ForUser("user-1"),
            Scope = scope,
            TenantId = tenantId,
            ExpiresAt = expiresAt
        };

    private static PermissionGrantInfo TenantGrant(string tenantId) => new()
    {
        PermissionName = new PermissionName("Books.View"),
        Subject = SubjectRef.ForUser("user-1"),
        Scope = PermissionGrantScope.Tenant,
        TenantId = new TenantId(tenantId)
    };

    private sealed class MutableTimeProvider : TimeProvider
    {
        private DateTimeOffset _utcNow;

        public MutableTimeProvider(DateTimeOffset utcNow) => _utcNow = utcNow;

        public override DateTimeOffset GetUtcNow() => _utcNow;

        public void Advance(TimeSpan delta) => _utcNow += delta;
    }
}
