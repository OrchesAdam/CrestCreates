using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Application.Contracts.DTOs.Permissions;
using CrestCreates.Application.Permissions;
using CrestCreates.Authorization;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.Core.Abstractions.Identity;
using CrestCreates.Domain.Permission;
using CrestCreates.Domain.Repositories.Permission;
using CrestCreates.Domain.Shared.Permissions;
using CrestCreates.MultiTenancy.Abstract;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;

namespace CrestCreates.Application.Tests.Permissions;

public class PermissionGrantAppServiceTests
{
    private const string CanonicalTenantId = "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa";
    private const string CompressedTenantId = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private static readonly RoleId StaffRoleId = new(Guid.Parse("5d4c1e2a-0000-4000-8000-000000000002"));
    private static readonly RoleId LibrarianRoleId = new(Guid.Parse("5d4c1e2a-0000-4000-8000-000000000001"));

    [Theory]
    [InlineData("tenant-a", "tenant-a", "tenant-a", "TENANT-A")]
    [InlineData(CompressedTenantId, CanonicalTenantId, CanonicalTenantId, "tenant-b")]
    public async Task My_permissions_use_the_authenticated_identity_without_management_permission(
        string contextTenantId, string principalTenantId, string expectedTenantId, string foreignTenantId)
    {
        var userId = Guid.NewGuid().ToString();
        var user = new Mock<ICurrentUser>();
        user.SetupGet(x => x.Id).Returns(userId);
        user.SetupGet(x => x.IsAuthenticated).Returns(true);
        user.SetupGet(x => x.TenantId).Returns(principalTenantId);
        user.SetupGet(x => x.Roles).Returns(["Approver"]);
        var tenant = new Mock<ICurrentTenant>();
        tenant.SetupGet(x => x.Id).Returns(contextTenantId);
        var roles = new Mock<IRoleRepository>(MockBehavior.Strict);
        var roleResolver = new Mock<IPermissionRoleResolver>();
        roleResolver
            .Setup(resolver => resolver.ResolveRoleIdAsync("Approver", It.IsAny<CancellationToken>()))
            .ReturnsAsync(StaffRoleId);
        var grants = new Mock<IPermissionGrantManager>();
        grants.Setup(x => x.GetEffectivePermissionsAsync(
                new SubjectId(userId),
                It.Is<IReadOnlyCollection<RoleId>>(ids => ids.SequenceEqual(new[] { StaffRoleId })),
                new TenantId(expectedTenantId),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([new PermissionName("HumanTask.Search"), new PermissionName("HumanTask.Complete")]);
        var service = new PermissionGrantAppService(grants.Object, roleResolver.Object, roles.Object,
            Mock.Of<IUserRepository>(), tenant.Object, Mock.Of<IPermissionChecker>(), user.Object);

        var result = await service.GetMyEffectivePermissionsAsync();
        result.UserId.Should().Be(userId);
        result.TenantId.Should().Be(expectedTenantId);
        result.Permissions.Should().Equal("HumanTask.Search", "HumanTask.Complete");

        tenant.SetupGet(x => x.Id).Returns(foreignTenantId);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.GetMyEffectivePermissionsAsync());
    }

    [Fact]
    public async Task My_permissions_use_authentication_provider_claims_instead_of_identity_roles()
    {
        const string userId = "customer-1";
        var user = new Mock<ICurrentUser>();
        user.SetupGet(x => x.Id).Returns(userId);
        user.SetupGet(x => x.IsAuthenticated).Returns(true);
        user.SetupGet(x => x.TenantId).Returns("tenant-a");
        user.SetupGet(x => x.Roles).Returns(["CustomerPortal.ApiKey"]);
        user.Setup(x => x.FindClaimValue(AuthenticationProviderClaimTypes.AuthenticationProvider))
            .Returns("CustomerApiKey");
        var tenant = new Mock<ICurrentTenant>();
        tenant.SetupGet(x => x.Id).Returns("tenant-a");
        var roles = new Mock<IRoleRepository>(MockBehavior.Strict);
        var roleResolver = new Mock<IPermissionRoleResolver>(MockBehavior.Strict);
        var grants = new Mock<IPermissionGrantManager>();
        var expectedProviderRoleKey = new ProviderRoleKey("CustomerApiKey", "CustomerPortal.ApiKey");
        grants.Setup(x => x.GetEffectivePermissionsAsync(
                new SubjectId(userId),
                It.Is<IReadOnlyCollection<ProviderRoleKey>>(keys => keys.SequenceEqual(new[] { expectedProviderRoleKey })),
                new TenantId("tenant-a"),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([new PermissionName("CustomerPortal.Search")]);
        var service = new PermissionGrantAppService(grants.Object, roleResolver.Object, roles.Object,
            Mock.Of<IUserRepository>(), tenant.Object, Mock.Of<IPermissionChecker>(), user.Object);

        var result = await service.GetMyEffectivePermissionsAsync();

        result.Permissions.Should().Equal("CustomerPortal.Search");
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.GetUserEffectivePermissionsAsync(userId, "tenant-a"));
        roles.VerifyNoOtherCalls();
        roleResolver.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task My_permissions_normalize_a_blank_authentication_provider_to_identity_permissions()
    {
        const string userId = "staff-1";
        var user = new Mock<ICurrentUser>();
        user.SetupGet(x => x.Id).Returns(userId);
        user.SetupGet(x => x.IsAuthenticated).Returns(true);
        user.SetupGet(x => x.TenantId).Returns("tenant-a");
        user.SetupGet(x => x.Roles).Returns(["Staff"]);
        user.Setup(x => x.FindClaimValue(AuthenticationProviderClaimTypes.AuthenticationProvider))
            .Returns("  ");
        var tenant = new Mock<ICurrentTenant>();
        tenant.SetupGet(x => x.Id).Returns("tenant-a");
        var roleResolver = new Mock<IPermissionRoleResolver>();
        roleResolver
            .Setup(resolver => resolver.ResolveRoleIdAsync("Staff", It.IsAny<CancellationToken>()))
            .ReturnsAsync(StaffRoleId);
        var grants = new Mock<IPermissionGrantManager>();
        grants.Setup(x => x.GetEffectivePermissionsAsync(
                new SubjectId(userId),
                It.Is<IReadOnlyCollection<RoleId>>(ids => ids.SequenceEqual(new[] { StaffRoleId })),
                new TenantId("tenant-a"),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([new PermissionName("Ticket.Search")]);
        var service = new PermissionGrantAppService(
            grants.Object,
            roleResolver.Object,
            Mock.Of<IRoleRepository>(),
            Mock.Of<IUserRepository>(),
            tenant.Object,
            Mock.Of<IPermissionChecker>(),
            user.Object);

        var result = await service.GetMyEffectivePermissionsAsync();

        result.Permissions.Should().Equal("Ticket.Search");
    }

    [Theory]
    [InlineData("tenant-a", "tenant-a", "tenant-a", "TENANT-A")]
    [InlineData(CanonicalTenantId, CompressedTenantId, CanonicalTenantId, "tenant-b")]
    public async Task GetUserEffectivePermissionsAsync_WithTenantId_OnlyUsesRolesInCurrentTenant(
        string contextTenantId, string requestedTenantId, string expectedTenantId, string foreignTenantId)
    {
        var permissionGrantManagerMock = new Mock<IPermissionGrantManager>();
        var roleRepositoryMock = new Mock<IRoleRepository>();
        var userRepositoryMock = new Mock<IUserRepository>();
        var currentTenantMock = new Mock<ICurrentTenant>();
        currentTenantMock.SetupGet(currentTenant => currentTenant.Id).Returns(contextTenantId);
        var permissionCheckerMock = new Mock<IPermissionChecker>();
        permissionCheckerMock
            .Setup(checker => checker.CheckAsync(It.IsAny<PermissionName>()))
            .Returns(Task.CompletedTask);

        var userId = Guid.Parse("11111111-1111-1111-1111-111111111111");
        userRepositoryMock
            .Setup(repository => repository.GetAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new User(userId, "librarian", "librarian@test", requestedTenantId));

        roleRepositoryMock
            .Setup(repository => repository.GetByUserIdAsync(It.IsAny<Guid>(), It.IsAny<System.Threading.CancellationToken>()))
            .ReturnsAsync(new List<Role>
            {
                new(LibrarianRoleId.Value, "Librarian", requestedTenantId),
                new(Guid.NewGuid(), "Auditor", foreignTenantId)
            });

        permissionGrantManagerMock
            .Setup(manager => manager.GetEffectivePermissionsAsync(
                new SubjectId("11111111-1111-1111-1111-111111111111"),
                It.Is<IReadOnlyCollection<RoleId>>(roles => roles.SequenceEqual(new[] { LibrarianRoleId })),
                new TenantId(expectedTenantId),
                It.IsAny<System.Threading.CancellationToken>()))
            .ReturnsAsync(new[] { new PermissionName("Books.View") });

        var service = new PermissionGrantAppService(
            permissionGrantManagerMock.Object,
            Mock.Of<IPermissionRoleResolver>(),
            roleRepositoryMock.Object,
            userRepositoryMock.Object,
            currentTenantMock.Object,
            permissionCheckerMock.Object,
            Mock.Of<ICurrentUser>());

        var result = await service.GetUserEffectivePermissionsAsync(
            "11111111-1111-1111-1111-111111111111",
            requestedTenantId);

        result.Should().BeEquivalentTo(new UserEffectivePermissionsDto
        {
            UserId = "11111111-1111-1111-1111-111111111111",
            TenantId = expectedTenantId,
            Permissions = new[] { "Books.View" }
        });
    }

    [Fact]
    public async Task GrantToUserAsync_WithoutManagePermission_DoesNotCallManagerOrUserRepository()
    {
        var (service, manager, users, _, _, checker) = CreateService();
        checker
            .Setup(c => c.CheckAsync(PermissionManagementPermissions.Manage))
            .ThrowsAsync(new CrestPermissionException(PermissionManagementPermissions.Manage));

        var action = async () => await service.GrantToUserAsync(
            Guid.NewGuid().ToString(),
            TenantScopedChange("tenant-a", "Books.View"));

        await action.Should().ThrowAsync<CrestPermissionException>();
        manager.VerifyNoOtherCalls();
        users.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task GrantToUserAsync_WithManagePermissionAndOwnedUser_Grants()
    {
        var (service, manager, users, _, _, checker) = CreateService(currentTenantId: "tenant-a");
        var userId = Guid.NewGuid();
        checker
            .Setup(c => c.CheckAsync(PermissionManagementPermissions.Manage))
            .Returns(Task.CompletedTask);
        users
            .Setup(repository => repository.GetAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new User(userId, "librarian", "librarian@test", "tenant-a"));
        manager
            .Setup(manager => manager.GrantAsync(It.IsAny<PermissionGrantInfo>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        await service.GrantToUserAsync(userId.ToString(), TenantScopedChange("tenant-a", "Books.View"));

        manager.Verify(
            manager => manager.GrantAsync(
                It.Is<PermissionGrantInfo>(grant =>
                    grant.Subject.Kind == PermissionGrantProviderType.User &&
                    grant.Subject.CanonicalKey == userId.ToString() &&
                    grant.Scope == PermissionGrantScope.Tenant &&
                    grant.TenantId == new TenantId("tenant-a")),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task GrantToUserAsync_InHostContext_RejectsUnknownUserBeforeManager()
    {
        var (service, manager, users, _, _, checker) = CreateService();
        var userId = Guid.NewGuid();
        checker
            .Setup(c => c.CheckAsync(PermissionManagementPermissions.Manage))
            .Returns(Task.CompletedTask);
        users
            .Setup(repository => repository.FindIdentityRecordAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((User?)null);

        var action = async () => await service.GrantToUserAsync(
            userId.ToString(),
            TenantScopedChange("tenant-a", "Books.View"));

        await action.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*不存在*");
        manager.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task GrantToUserAsync_PassesExpiryToManager()
    {
        var (service, manager, users, _, _, checker) = CreateService(currentTenantId: "tenant-a");
        var userId = Guid.NewGuid();
        var expiry = DateTime.UtcNow.AddHours(2);
        checker
            .Setup(c => c.CheckAsync(PermissionManagementPermissions.Manage))
            .Returns(Task.CompletedTask);
        users
            .Setup(repository => repository.GetAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new User(userId, "librarian", "librarian@test", "tenant-a"));
        manager
            .Setup(value => value.GrantAsync(It.IsAny<PermissionGrantInfo>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        var change = TenantScopedChange("tenant-a", "Books.View");
        change.ExpiresAt = expiry;

        await service.GrantToUserAsync(userId.ToString(), change);

        manager.Verify(
            value => value.GrantAsync(
                It.Is<PermissionGrantInfo>(grant => grant.ExpiresAt == expiry),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task GrantToUserAsync_WithManagePermissionButForeignTenantUser_DoesNotCallManager()
    {
        var (service, manager, users, _, _, checker) = CreateService(currentTenantId: "tenant-a");
        var userId = Guid.NewGuid();
        checker
            .Setup(c => c.CheckAsync(PermissionManagementPermissions.Manage))
            .Returns(Task.CompletedTask);
        users
            .Setup(repository => repository.GetAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new User(userId, "foreign", "foreign@test", "tenant-b"));

        var action = async () => await service.GrantToUserAsync(
            userId.ToString(),
            TenantScopedChange("tenant-a", "Books.View"));

        await action.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*不属于租户*");
        manager.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task RoleRoutes_RejectUnresolvedRoleBeforeManager()
    {
        var (service, manager, _, roles, roleResolver, checker) = CreateService(currentTenantId: "tenant-a");
        checker.Setup(value => value.CheckAsync(It.IsAny<PermissionName>())).Returns(Task.CompletedTask);
        roles
            .Setup(repository => repository.FindByNameAsync("Librarian", "tenant-a", It.IsAny<CancellationToken>()))
            .ReturnsAsync((Role?)null);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.GetRoleGrantsAsync("Librarian"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RevokeFromRoleAsync(
            "Librarian", TenantScopedChange("tenant-a", "Books.View")));

        manager.VerifyNoOtherCalls();
        roles.Verify(
            repository => repository.FindByNameAsync("Librarian", "tenant-a", It.IsAny<CancellationToken>()),
            Times.Exactly(2));
        roleResolver.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Role_grants_remain_manageable_after_the_role_is_deactivated()
    {
        var (service, manager, _, roles, roleResolver, checker) = CreateService(currentTenantId: "tenant-a");
        checker.Setup(value => value.CheckAsync(It.IsAny<PermissionName>())).Returns(Task.CompletedTask);
        roles
            .Setup(repository => repository.FindByNameAsync("Librarian", "tenant-a", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Role(LibrarianRoleId.Value, "Librarian", "tenant-a") { IsActive = false });
        manager
            .Setup(value => value.GetGrantsAsync(
                It.Is<SubjectRef>(subject => subject.Kind == PermissionGrantProviderType.Role &&
                                             subject.CanonicalKey == LibrarianRoleId.ToString()),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<PermissionGrantInfo>());
        manager
            .Setup(value => value.RevokeAsync(It.IsAny<PermissionGrantInfo>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var grants = await service.GetRoleGrantsAsync("Librarian");
        await service.RevokeFromRoleAsync("Librarian", TenantScopedChange("tenant-a", "Books.View"));

        grants.Should().BeEmpty();
        manager.Verify(
            value => value.RevokeAsync(
                It.Is<PermissionGrantInfo>(grant =>
                    grant.Subject.Kind == PermissionGrantProviderType.Role &&
                    grant.Subject.CanonicalKey == LibrarianRoleId.ToString()),
                It.IsAny<CancellationToken>()),
            Times.Once);
        roleResolver.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Role_management_rejects_a_collation_case_variant_before_manager()
    {
        var (service, manager, _, roles, _, checker) = CreateService(currentTenantId: "tenant-a");
        checker.Setup(value => value.CheckAsync(It.IsAny<PermissionName>())).Returns(Task.CompletedTask);
        roles
            .Setup(repository => repository.FindByNameAsync("Librarian", "tenant-a", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Role(LibrarianRoleId.Value, "librarian", "tenant-a"));

        var action = async () => await service.GetRoleGrantsAsync("Librarian");

        await action.Should().ThrowAsync<InvalidOperationException>().WithMessage("*不属于当前租户*");
        manager.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task RevokeFromUserAsync_CrossTenantWithoutPermission_DoesNotCallManager()
    {
        var (service, manager, _, _, _, checker) = CreateService(currentTenantId: "tenant-a");
        checker
            .Setup(c => c.CheckAsync(PermissionManagementPermissions.Manage))
            .ThrowsAsync(new CrestPermissionException(PermissionManagementPermissions.Manage));

        var action = async () => await service.RevokeFromUserAsync(
            Guid.NewGuid().ToString(),
            TenantScopedChange("tenant-b", "Books.View"));

        await action.Should().ThrowAsync<CrestPermissionException>();
        manager.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("grant")]
    [InlineData("revoke")]
    public async Task Provider_role_tenant_scope_mutations_reject_a_foreign_bound_tenant(string operation)
    {
        var (service, manager, _, _, _, checker) = CreateService(currentTenantId: "tenant-a");
        checker
            .Setup(c => c.CheckAsync(PermissionManagementPermissions.Manage))
            .Returns(Task.CompletedTask);
        var change = TenantScopedChange("tenant-b", "Portal.Search");

        Func<Task> action = operation == "grant"
            ? () => service.GrantToAuthenticationProviderRoleAsync("Portal:Role", change)
            : () => service.RevokeFromAuthenticationProviderRoleAsync("Portal:Role", change);

        await action.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*只能在该租户上下文中变更*");
        manager.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task RevokeFromUserAsync_CrossTenantTarget_IsRejectedBeforeManager()
    {
        var (service, manager, _, _, _, checker) = CreateService(currentTenantId: "tenant-a");
        checker
            .Setup(c => c.CheckAsync(PermissionManagementPermissions.Manage))
            .Returns(Task.CompletedTask);

        var action = async () => await service.RevokeFromUserAsync(
            Guid.NewGuid().ToString(),
            TenantScopedChange("tenant-b", "Books.View"));

        await action.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*只能在该租户上下文中变更*");
        manager.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task GetUserGrantsAsync_WithoutReadPermission_DoesNotCallManager()
    {
        var (service, manager, _, _, _, checker) = CreateService();
        checker
            .Setup(c => c.CheckAsync(PermissionManagementPermissions.Read))
            .ThrowsAsync(new CrestPermissionException(PermissionManagementPermissions.Read));

        var action = async () => await service.GetUserGrantsAsync(Guid.NewGuid().ToString());

        await action.Should().ThrowAsync<CrestPermissionException>();
        manager.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("user", "tenant-a", "tenant-a", "TENANT-A", "tenant-a")]
    [InlineData("role", CanonicalTenantId, CompressedTenantId, "tenant-b", CanonicalTenantId)]
    public async Task Grant_reads_only_return_global_and_current_tenant_grants(
        string subject, string contextTenantId, string storedTenantId, string foreignTenantId, string expectedTenantId)
    {
        var (service, manager, users, roles, _, checker) = CreateService(currentTenantId: contextTenantId);
        checker.Setup(value => value.CheckAsync(PermissionManagementPermissions.Read)).Returns(Task.CompletedTask);
        var userId = Guid.NewGuid();
        users.Setup(repository => repository.GetAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new User(userId, "reader", "reader@test", storedTenantId));
        roles
            .Setup(repository => repository.FindByNameAsync("Administrators", It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Role(LibrarianRoleId.Value, "Administrators", contextTenantId));
        var subjectRef = subject == "user"
            ? SubjectRef.ForUser(userId.ToString("D"))
            : SubjectRef.ForRole(LibrarianRoleId);
        var storedTenant = new TenantId(storedTenantId);
        manager.Setup(value => value.GetGrantsAsync(
                It.Is<SubjectRef>(value => value.Kind == subjectRef.Kind &&
                                           value.CanonicalKey == subjectRef.CanonicalKey),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(
            [
                new PermissionGrantInfo
                {
                    PermissionName = new PermissionName("Global"),
                    Subject = subjectRef,
                    Scope = PermissionGrantScope.Global
                },
                new PermissionGrantInfo
                {
                    PermissionName = new PermissionName("Current"),
                    Subject = subjectRef,
                    Scope = PermissionGrantScope.Tenant,
                    TenantId = storedTenant,
                },
                new PermissionGrantInfo
                {
                    PermissionName = new PermissionName("Current"),
                    Subject = subjectRef,
                    Scope = PermissionGrantScope.Tenant,
                    TenantId = new TenantId(expectedTenantId),
                },
                new PermissionGrantInfo
                {
                    PermissionName = new PermissionName("Foreign"),
                    Subject = subjectRef,
                    Scope = PermissionGrantScope.Tenant,
                    TenantId = new TenantId(foreignTenantId),
                },
            ]);

        var grants = subject == "user"
            ? await service.GetUserGrantsAsync(userId.ToString())
            : await service.GetRoleGrantsAsync("Administrators");

        grants.Select(grant => grant.PermissionName).Should().BeEquivalentTo("Global", "Current");
        grants.Single(grant => grant.PermissionName == "Current").TenantId.Should().Be(expectedTenantId);
    }

    [Theory]
    [InlineData("tenant-b")]
    [InlineData("TENANT-A")]
    public async Task GetUserEffectivePermissionsAsync_WithForeignTenantId_IsRejectedBeforeLookup(string foreignTenantId)
    {
        var (service, manager, users, _, _, checker) = CreateService(currentTenantId: "tenant-a");
        checker
            .Setup(c => c.CheckAsync(PermissionManagementPermissions.Read))
            .Returns(Task.CompletedTask);

        var action = async () => await service.GetUserEffectivePermissionsAsync(
            Guid.NewGuid().ToString(),
            foreignTenantId);

        await action.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*只能读取本租户*");
        manager.VerifyNoOtherCalls();
        users.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("grant-user", "tenant-a", " tenant-a ")]
    [InlineData("revoke-user", "tenant-a", " tenant-a ")]
    [InlineData("grant-role", "tenant-a", " tenant-a ")]
    [InlineData("revoke-role", "tenant-a", " tenant-a ")]
    [InlineData("grant-user", CompressedTenantId, CanonicalTenantId)]
    [InlineData("revoke-role", CanonicalTenantId, CompressedTenantId)]
    public async Task TenantScopedMutation_WithEquivalentTenantId_RejectsMissingSubjectBeforeManager(
        string operation, string contextTenantId, string requestedTenantId)
    {
        var (service, manager, users, roles, roleResolver, checker) = CreateService(currentTenantId: contextTenantId);
        checker
            .Setup(c => c.CheckAsync(PermissionManagementPermissions.Manage))
            .Returns(Task.CompletedTask);
        var userId = Guid.NewGuid();
        users
            .Setup(repository => repository.GetAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((User?)null);
        roles
            .Setup(repository => repository.FindByNameAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Role?)null);

        var action = CreateMutation(service, operation, userId, requestedTenantId);

        await action.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*不属于*租户*");
        manager.VerifyNoOtherCalls();

        if (operation.EndsWith("user", StringComparison.Ordinal))
        {
            users.Verify(
                repository => repository.GetAsync(userId, It.IsAny<CancellationToken>()),
                Times.Once,
                "the normalized tenant must reach the subject ownership check instead of the cross-tenant early return");
        }
        else
        {
            roles.Verify(
                repository => repository.FindByNameAsync(
                    "Librarian", It.IsAny<string>(), It.IsAny<CancellationToken>()),
                Times.Once);
            roleResolver.VerifyNoOtherCalls();
        }
    }

    [Theory]
    [InlineData("grant-user")]
    [InlineData("revoke-user")]
    [InlineData("grant-role")]
    [InlineData("revoke-role")]
    public async Task TenantScopedMutation_WithWhitespaceInputs_PassesOneNormalizedGrantToManager(string operation)
    {
        var (service, manager, users, roles, _, checker) = CreateService(currentTenantId: " tenant-a ");
        checker
            .Setup(c => c.CheckAsync(PermissionManagementPermissions.Manage))
            .Returns(Task.CompletedTask);
        var userId = Guid.NewGuid();
        users
            .Setup(repository => repository.GetAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new User(userId, "librarian", "librarian@test", "tenant-a"));
        roles
            .Setup(repository => repository.FindByNameAsync(
                "Librarian", "tenant-a", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Role(LibrarianRoleId.Value, "Librarian", "tenant-a"));
        manager
            .Setup(m => m.GrantAsync(It.IsAny<PermissionGrantInfo>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        manager
            .Setup(m => m.RevokeAsync(It.IsAny<PermissionGrantInfo>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        await CreateMutation(service, operation, userId, " tenant-a ")();

        var isUserOperation = operation.EndsWith("user", StringComparison.Ordinal);
        var expectedKind = isUserOperation
            ? PermissionGrantProviderType.User
            : PermissionGrantProviderType.Role;
        var expectedProviderKey = isUserOperation
            ? userId.ToString()
            : LibrarianRoleId.ToString();
        if (operation.StartsWith("grant", StringComparison.Ordinal))
        {
            manager.Verify(
                m => m.GrantAsync(
                    It.Is<PermissionGrantInfo>(grant =>
                        grant.PermissionName == "Books.View" &&
                        grant.Subject.Kind == expectedKind &&
                        grant.Subject.CanonicalKey == expectedProviderKey &&
                        grant.Scope == PermissionGrantScope.Tenant &&
                        grant.TenantId == new TenantId("tenant-a")),
                    It.IsAny<CancellationToken>()),
                Times.Once);
        }
        else
        {
            manager.Verify(
                m => m.RevokeAsync(
                    It.Is<PermissionGrantInfo>(grant =>
                        grant.PermissionName == "Books.View" &&
                        grant.Subject.Kind == expectedKind &&
                        grant.Subject.CanonicalKey == expectedProviderKey &&
                        grant.Scope == PermissionGrantScope.Tenant &&
                        grant.TenantId == new TenantId("tenant-a")),
                    It.IsAny<CancellationToken>()),
                Times.Once);
        }
    }

    [Theory]
    [InlineData("grant-user")]
    [InlineData("revoke-user")]
    [InlineData("grant-role")]
    [InlineData("revoke-role")]
    public async Task TenantScopedMutation_WithWhitespaceTenantId_ReachesRealManagerButNeverWritesMissingSubject(string operation)
    {
        var grants = new Mock<IPermissionGrantRepository>();
        var store = new Mock<IPermissionGrantStore>();
        var tenant = new Mock<ICurrentTenant>();
        tenant.SetupGet(currentTenant => currentTenant.Id).Returns("tenant-a");
        var scopeValidator = new TenantPermissionScopeValidator(
            tenant.Object,
            new Mock<ICurrentUser>().Object,
            new Mock<ITenantProvider>().Object,
            Mock.Of<Microsoft.Extensions.Logging.ILogger<TenantPermissionScopeValidator>>());
        var manager = new PermissionGrantManager(
            grants.Object,
            store.Object,
            scopeValidator,
            PermissionKernelTestDefinitions.CreateDefault(),
            Mock.Of<IPermissionGrantAuditSink>(),
            new Mock<ICurrentUser>().Object,
            TimeProvider.System,
            new PermissionEvaluationCache());

        var users = new Mock<IUserRepository>();
        var roles = new Mock<IRoleRepository>();
        users
            .Setup(repository => repository.GetAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((User?)null);
        roles
            .Setup(repository => repository.FindByNameAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Role?)null);
        var roleResolver = new Mock<IPermissionRoleResolver>();
        var checker = new Mock<IPermissionChecker>();
        checker
            .Setup(c => c.CheckAsync(PermissionManagementPermissions.Manage))
            .Returns(Task.CompletedTask);

        var service = new PermissionGrantAppService(
            manager, roleResolver.Object, roles.Object, users.Object, tenant.Object, checker.Object, Mock.Of<ICurrentUser>());

        var action = CreateMutation(service, operation, Guid.NewGuid(), " tenant-a ");

        await action.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*不属于*租户*");
        grants.VerifyNoOtherCalls();
        store.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("grant-provider")]
    [InlineData("revoke-provider")]
    [InlineData("read-provider")]
    public async Task Provider_role_access_rejects_authenticated_tenant_subject_without_matching_context(string operation)
    {
        var manager = new Mock<IPermissionGrantManager>();
        var checker = new Mock<IPermissionChecker>();
        checker.Setup(value => value.CheckAsync(It.IsAny<PermissionName>())).Returns(Task.CompletedTask);
        var user = new Mock<ICurrentUser>();
        user.SetupGet(value => value.IsAuthenticated).Returns(true);
        user.SetupGet(value => value.TenantId).Returns("tenant-a");
        var service = new PermissionGrantAppService(
            manager.Object, Mock.Of<IPermissionRoleResolver>(), Mock.Of<IRoleRepository>(), Mock.Of<IUserRepository>(),
            Mock.Of<ICurrentTenant>(), checker.Object, user.Object);
        var change = TenantScopedChange("tenant-a", "Books.View");

        Func<Task> action = operation switch
        {
            "grant-provider" => () => service.GrantToAuthenticationProviderRoleAsync("Provider:Role", change),
            "revoke-provider" => () => service.RevokeFromAuthenticationProviderRoleAsync("Provider:Role", change),
            _ => () => service.GetAuthenticationProviderRoleGrantsAsync("Provider:Role"),
        };

        await action.Should().ThrowAsync<UnauthorizedAccessException>();
        manager.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Provider_role_access_allows_authenticated_host_subject_without_tenant_context()
    {
        var manager = new Mock<IPermissionGrantManager>();
        manager.Setup(value => value.GetGrantsAsync(
                It.Is<SubjectRef>(subject =>
                    subject.Kind == PermissionGrantProviderType.AuthenticationProviderRole &&
                    subject.CanonicalKey == "Provider:Role"),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<PermissionGrantInfo>());
        var checker = new Mock<IPermissionChecker>();
        checker.Setup(value => value.CheckAsync(PermissionManagementPermissions.Read)).Returns(Task.CompletedTask);
        var user = new Mock<ICurrentUser>();
        user.SetupGet(value => value.IsAuthenticated).Returns(true);
        user.SetupGet(value => value.IsSuperAdmin).Returns(false);
        user.SetupGet(value => value.TenantId).Returns((string?)null!);
        var service = new PermissionGrantAppService(
            manager.Object, Mock.Of<IPermissionRoleResolver>(), Mock.Of<IRoleRepository>(), Mock.Of<IUserRepository>(),
            Mock.Of<ICurrentTenant>(), checker.Object, user.Object);

        var grants = await service.GetAuthenticationProviderRoleGrantsAsync("Provider:Role");

        grants.Should().BeEmpty();
        manager.Verify(value => value.GetGrantsAsync(
            It.Is<SubjectRef>(subject =>
                subject.Kind == PermissionGrantProviderType.AuthenticationProviderRole &&
                subject.CanonicalKey == "Provider:Role"),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public void AddPermissionManagement_RegistersPermissionDefinitions()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddCrestAuthorization();
        services.AddPermissionManagement();

        using var provider = services.BuildServiceProvider();
        var definitions = provider.GetRequiredService<IPermissionDefinitionManager>();

        definitions.GetOrNull(PermissionManagementPermissions.Read).Should().NotBeNull();
        definitions.GetOrNull(PermissionManagementPermissions.Manage).Should().NotBeNull();
    }

    private static Func<Task> CreateMutation(
        PermissionGrantAppService service,
        string operation,
        Guid userId,
        string tenantId)
    {
        var change = TenantScopedChange(tenantId, " Books.View ");
        return operation switch
        {
            "grant-user" => () => service.GrantToUserAsync($" {userId} ", change),
            "revoke-user" => () => service.RevokeFromUserAsync($" {userId} ", change),
            "grant-role" => () => service.GrantToRoleAsync(" Librarian ", change),
            "revoke-role" => () => service.RevokeFromRoleAsync(" Librarian ", change),
            _ => throw new ArgumentOutOfRangeException(nameof(operation), operation, null)
        };
    }

    private static (
        PermissionGrantAppService Service,
        Mock<IPermissionGrantManager> Manager,
        Mock<IUserRepository> Users,
        Mock<IRoleRepository> Roles,
        Mock<IPermissionRoleResolver> RoleResolver,
        Mock<IPermissionChecker> Checker) CreateService(string? currentTenantId = null)
    {
        var manager = new Mock<IPermissionGrantManager>();
        var users = new Mock<IUserRepository>();
        var roles = new Mock<IRoleRepository>();
        var roleResolver = new Mock<IPermissionRoleResolver>();
        var tenant = new Mock<ICurrentTenant>();
        tenant.SetupGet(currentTenant => currentTenant.Id).Returns(currentTenantId);
        var checker = new Mock<IPermissionChecker>();

        return (
            new PermissionGrantAppService(manager.Object, roleResolver.Object, roles.Object, users.Object,
                tenant.Object, checker.Object, Mock.Of<ICurrentUser>()),
            manager,
            users,
            roles,
            roleResolver,
            checker);
    }

    private static PermissionGrantChangeDto TenantScopedChange(string tenantId, string permissionName) => new()
    {
        PermissionName = permissionName,
        Scope = PermissionGrantScope.Tenant,
        TenantId = tenantId
    };
}
