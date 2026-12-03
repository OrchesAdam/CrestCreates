using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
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
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace CrestCreates.Application.Tests.Permissions;

public class ExecutionFrameResolverTests
{
    private readonly Mock<ICurrentPrincipalAccessor> _principalAccessor = new();
    private readonly Mock<IUserRepository> _userRepository = new();
    private readonly Mock<IPermissionGrantManager> _grantManager = new();
    private readonly Mock<IRoleRepository> _roleRepository = new();
    private readonly Mock<ICurrentTenant> _currentTenant = new();
    private readonly ExecutionFrameResolver _resolver;

    public ExecutionFrameResolverTests()
    {
        _currentTenant.SetupGet(tenant => tenant.Id).Returns("tenant-a");
        _roleRepository.Setup(repository => repository.GetByUserIdAsync(
                It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<Role>());
        _grantManager
            .Setup(manager => manager.GetEffectivePermissionsAsync(
                It.IsAny<SubjectId>(),
                It.IsAny<IReadOnlyCollection<RoleId>>(),
                It.IsAny<TenantId?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<PermissionName>());
        _grantManager
            .Setup(manager => manager.GetEffectivePermissionsAsync(
                It.IsAny<SubjectId>(),
                It.IsAny<IReadOnlyCollection<ProviderRoleKey>>(),
                It.IsAny<TenantId?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<PermissionName>());

        _resolver = new ExecutionFrameResolver(
            _principalAccessor.Object,
            _userRepository.Object,
            _grantManager.Object,
            _roleRepository.Object,
            _currentTenant.Object,
            NullLogger<ExecutionFrameResolver>.Instance);
    }

    [Fact]
    public async Task ResolveAsync_WhenPrincipalIsAnonymous_ResolvesAnonymousFrameWithResolvedTenant()
    {
        _principalAccessor.SetupGet(accessor => accessor.Principal).Returns(new ClaimsPrincipal(new ClaimsIdentity()));

        var resolution = await _resolver.ResolveAsync(ExecutionFrameResolutionContext.Default);

        resolution.Succeeded.Should().BeTrue();
        resolution.Frame!.IsAuthenticated.Should().BeFalse();
        resolution.Frame.IsSuperAdmin.Should().BeFalse();
        resolution.Frame.TenantId.Should().Be(new TenantId("tenant-a"));
        _userRepository.Verify(
            repository => repository.FindIdentityRecordAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task ResolveAsync_WhenAuthenticatedPrincipalHasNoSubjectClaim_RejectsIdentityNotActive()
    {
        _principalAccessor.SetupGet(accessor => accessor.Principal)
            .Returns(new ClaimsPrincipal(new ClaimsIdentity(new[]
            {
                new Claim(ClaimTypes.Name, "user-without-subject")
            }, "Test")));

        var resolution = await _resolver.ResolveAsync(ExecutionFrameResolutionContext.Default);

        resolution.Rejection.Should().Be(ExecutionFrameRejection.IdentityNotActive);
    }

    [Fact]
    public async Task ResolveAsync_WhenIdentityRecordIsMissingOrInactive_RejectsIdentityNotActive()
    {
        var subjectId = Guid.NewGuid();
        _principalAccessor.SetupGet(accessor => accessor.Principal).Returns(AuthenticatedPrincipal(subjectId));
        _userRepository
            .Setup(repository => repository.FindIdentityRecordAsync(subjectId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((User?)null);

        var missing = await _resolver.ResolveAsync(ExecutionFrameResolutionContext.Default);

        _userRepository
            .Setup(repository => repository.FindIdentityRecordAsync(subjectId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new User(subjectId, "inactive", "inactive@test.local", "tenant-a") { IsActive = false });
        var inactive = await _resolver.ResolveAsync(ExecutionFrameResolutionContext.Default);

        missing.Rejection.Should().Be(ExecutionFrameRejection.IdentityNotActive);
        inactive.Rejection.Should().Be(ExecutionFrameRejection.IdentityNotActive);
    }

    [Fact]
    public async Task ResolveAsync_WhenIdentityIsActive_ResolvesRoleIdsAndGrantedPermissions()
    {
        var subjectId = Guid.NewGuid();
        var roleId = new RoleId(Guid.NewGuid());
        var permission = new PermissionName("Tickets.View");
        _principalAccessor.SetupGet(accessor => accessor.Principal)
            .Returns(AuthenticatedPrincipal(subjectId,
                ("role", "Administrators"), (AuthenticationProviderClaimTypes.AuthenticationProvider, "  ")));
        _userRepository
            .Setup(repository => repository.FindIdentityRecordAsync(subjectId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new User(subjectId, "admin", "admin@test.local", "tenant-a"));
        var membership = _roleRepository.SetupSequence(repository =>
            repository.GetByUserIdAsync(subjectId, It.IsAny<CancellationToken>()));
        membership.ReturnsAsync(new List<Role>
        {
            new(roleId.Value, "Administrators", "tenant-a"),
            new(Guid.NewGuid(), "Foreign", "tenant-b"),
            new(Guid.NewGuid(), "Inactive", "tenant-a") { IsActive = false }
        });
        membership.ReturnsAsync(new List<Role>());
        _grantManager
            .Setup(manager => manager.GetEffectivePermissionsAsync(
                It.IsAny<SubjectId>(),
                It.Is<IReadOnlyCollection<RoleId>>(roles => roles.Contains(roleId)),
                It.Is<TenantId?>(tenant => tenant == new TenantId("tenant-a")),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { permission });

        var resolution = await _resolver.ResolveAsync(ExecutionFrameResolutionContext.Default);

        resolution.Succeeded.Should().BeTrue();
        var frame = resolution.Frame!;
        frame.IsSuperAdmin.Should().BeFalse();
        frame.AuthenticationProvider.Should().BeNull();
        frame.SubjectId.Should().Be(new SubjectId(subjectId.ToString()));
        frame.SubjectTenantId.Should().Be(new TenantId("tenant-a"));
        frame.RoleIds.Should().Equal(roleId);
        frame.RoleNames.Should().Equal("Administrators");
        frame.IsGranted(permission).Should().BeTrue();

        var afterRemoval = await _resolver.ResolveAsync(ExecutionFrameResolutionContext.Default);

        afterRemoval.Frame!.RoleIds.Should().BeEmpty();
        afterRemoval.Frame.RoleNames.Should().BeEmpty();
        afterRemoval.Frame.IsGranted(permission).Should().BeFalse();
    }

    [Fact]
    public async Task ResolveAsync_WhenIdentityRecordIsSuperAdmin_UsesTheDirectoryFactNotTheClaim()
    {
        var subjectId = Guid.NewGuid();
        _principalAccessor.SetupGet(accessor => accessor.Principal)
            .Returns(AuthenticatedPrincipal(subjectId, ("is_super_admin", "false")));
        _userRepository
            .Setup(repository => repository.FindIdentityRecordAsync(subjectId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new User(subjectId, "root", "root@test.local", "tenant-a") { IsSuperAdmin = true });

        var resolution = await _resolver.ResolveAsync(ExecutionFrameResolutionContext.Default);

        resolution.Succeeded.Should().BeTrue();
        resolution.Frame!.IsSuperAdmin.Should().BeTrue("the directory identity record is the only superadmin fact");
        resolution.Frame.Permissions.Should().BeEmpty("superadmin admission needs no grant rows");
        _grantManager.Verify(
            manager => manager.GetEffectivePermissionsAsync(
                It.IsAny<SubjectId>(),
                It.IsAny<IReadOnlyCollection<RoleId>>(),
                It.IsAny<TenantId?>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task ResolveAsync_WhenOnlyTheClaimSaysSuperAdmin_TheIdentityRecordWins()
    {
        var subjectId = Guid.NewGuid();
        _principalAccessor.SetupGet(accessor => accessor.Principal)
            .Returns(AuthenticatedPrincipal(subjectId, ("is_super_admin", "true")));
        _userRepository
            .Setup(repository => repository.FindIdentityRecordAsync(subjectId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new User(subjectId, "user", "user@test.local", "tenant-a"));

        var resolution = await _resolver.ResolveAsync(ExecutionFrameResolutionContext.Default);

        resolution.Succeeded.Should().BeTrue();
        resolution.Frame!.IsSuperAdmin.Should().BeFalse(
            "a forged is_super_admin claim must never grant superadmin admission");
    }

    [Fact]
    public async Task ResolveAsync_WhenIdentityTenantMatchesResolvedTenant_Admits()
    {
        var subjectId = Guid.NewGuid();
        _principalAccessor.SetupGet(accessor => accessor.Principal).Returns(AuthenticatedPrincipal(subjectId));
        _userRepository
            .Setup(repository => repository.FindIdentityRecordAsync(subjectId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new User(subjectId, "tenant-user", "tenant@test.local", "tenant-a"));

        var resolution = await _resolver.ResolveAsync(ExecutionFrameResolutionContext.Default);

        resolution.Succeeded.Should().BeTrue();
    }

    [Fact]
    public async Task ResolveAsync_WhenIdentityTenantDiffersFromResolvedTenant_RejectsTenantBoundaryViolation()
    {
        var subjectId = Guid.NewGuid();
        _principalAccessor.SetupGet(accessor => accessor.Principal).Returns(AuthenticatedPrincipal(subjectId));
        _userRepository
            .Setup(repository => repository.FindIdentityRecordAsync(subjectId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new User(subjectId, "tenant-user", "tenant@test.local", "tenant-b"));

        var resolution = await _resolver.ResolveAsync(ExecutionFrameResolutionContext.Default);

        resolution.Rejection.Should().Be(ExecutionFrameRejection.TenantBoundaryViolation);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task ResolveAsync_WhenTenantBoundSubjectEntersBlankContext_RequiresExplicitEndpointOptIn(
        bool isTenantAgnosticEndpoint,
        bool allowTenantPrincipalWithoutContext)
    {
        _currentTenant.SetupGet(tenant => tenant.Id).Returns(string.Empty);
        var subjectId = Guid.NewGuid();
        _principalAccessor.SetupGet(accessor => accessor.Principal).Returns(AuthenticatedPrincipal(subjectId));
        _userRepository
            .Setup(repository => repository.FindIdentityRecordAsync(subjectId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new User(subjectId, "tenant-user", "tenant@test.local", "tenant-a"));

        var resolution = await _resolver.ResolveAsync(new ExecutionFrameResolutionContext(
            isTenantAgnosticEndpoint,
            allowTenantPrincipalWithoutContext));

        resolution.Rejection.Should().Be(ExecutionFrameRejection.TenantBoundaryViolation);
    }

    [Fact]
    public async Task ResolveAsync_WhenTenantBoundSubjectEntersAllowedTenantAgnosticEndpoint_Admits()
    {
        _currentTenant.SetupGet(tenant => tenant.Id).Returns(string.Empty);
        var subjectId = Guid.NewGuid();
        _principalAccessor.SetupGet(accessor => accessor.Principal).Returns(AuthenticatedPrincipal(subjectId));
        _userRepository
            .Setup(repository => repository.FindIdentityRecordAsync(subjectId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new User(subjectId, "tenant-user", "tenant@test.local", "tenant-a"));

        var resolution = await _resolver.ResolveAsync(new ExecutionFrameResolutionContext(
            IsTenantAgnosticEndpoint: true,
            AllowTenantPrincipalWithoutContext: true));

        resolution.Succeeded.Should().BeTrue();
        resolution.Frame!.TenantId.Should().BeNull();
        resolution.Frame.SubjectTenantId.Should().Be(new TenantId("tenant-a"));
    }

    [Fact]
    public async Task ResolveAsync_WhenProviderSubject_ReadsProviderRoleGrantsAndNeverLooksUpIdentity()
    {
        var subjectId = Guid.NewGuid();
        var providerRoleKey = new ProviderRoleKey("customer-portal", "api-key");
        _principalAccessor.SetupGet(accessor => accessor.Principal)
            .Returns(AuthenticatedPrincipal(
                subjectId,
                (AuthenticationProviderClaimTypes.AuthenticationProvider, "customer-portal"),
                ("role", "api-key"),
                ("TenantId", "tenant-a")));
        _grantManager
            .Setup(manager => manager.GetEffectivePermissionsAsync(
                It.IsAny<SubjectId>(),
                It.Is<IReadOnlyCollection<ProviderRoleKey>>(keys => keys.Contains(providerRoleKey)),
                It.IsAny<TenantId?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { new PermissionName("Tickets.Create") });

        var resolution = await _resolver.ResolveAsync(ExecutionFrameResolutionContext.Default);

        resolution.Succeeded.Should().BeTrue();
        var frame = resolution.Frame!;
        frame.IsSuperAdmin.Should().BeFalse("provider subjects are never superadmin");
        frame.AuthenticationProvider.Should().Be("customer-portal");
        frame.ProviderRoleKeys.Should().Equal(providerRoleKey);
        frame.IsGranted(new PermissionName("Tickets.Create")).Should().BeTrue();
        _userRepository.Verify(
            repository => repository.FindIdentityRecordAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task ResolveAsync_WhenProviderTenantClaimMatches_AdmitsWithTheClaimBinding()
    {
        var subjectId = Guid.NewGuid();
        _principalAccessor.SetupGet(accessor => accessor.Principal)
            .Returns(AuthenticatedPrincipal(
                subjectId,
                (AuthenticationProviderClaimTypes.AuthenticationProvider, "customer-portal"),
                ("role", "api-key"),
                ("TenantId", "tenant-a")));

        var resolution = await _resolver.ResolveAsync(ExecutionFrameResolutionContext.Default);

        resolution.Succeeded.Should().BeTrue();
        resolution.Frame!.SubjectTenantId.Should().Be(
            new TenantId("tenant-a"),
            "the authentication handler's tenant claim is the provider subject's binding");
    }

    [Fact]
    public async Task ResolveAsync_WhenProviderTenantClaimDiffersFromResolvedTenant_RejectsTenantBoundaryViolation()
    {
        var subjectId = Guid.NewGuid();
        _principalAccessor.SetupGet(accessor => accessor.Principal)
            .Returns(AuthenticatedPrincipal(
                subjectId,
                (AuthenticationProviderClaimTypes.AuthenticationProvider, "customer-portal"),
                ("role", "api-key"),
                ("TenantId", "tenant-b")));

        var resolution = await _resolver.ResolveAsync(ExecutionFrameResolutionContext.Default);

        resolution.Rejection.Should().Be(ExecutionFrameRejection.TenantBoundaryViolation);
    }

    [Fact]
    public async Task ResolveAsync_WhenProviderHasNoTenantClaimInATenantContext_RejectsTenantBoundaryViolation()
    {
        var subjectId = Guid.NewGuid();
        _principalAccessor.SetupGet(accessor => accessor.Principal)
            .Returns(AuthenticatedPrincipal(
                subjectId,
                (AuthenticationProviderClaimTypes.AuthenticationProvider, "customer-portal"),
                ("role", "api-key")));

        var resolution = await _resolver.ResolveAsync(ExecutionFrameResolutionContext.Default);

        resolution.Rejection.Should().Be(ExecutionFrameRejection.TenantBoundaryViolation);
    }

    private static ClaimsPrincipal AuthenticatedPrincipal(Guid subjectId, params (string Type, string Value)[] claims)
    {
        var identityClaims = new List<Claim> { new(ClaimTypes.NameIdentifier, subjectId.ToString()) };
        foreach (var (type, value) in claims)
        {
            identityClaims.Add(new Claim(type, value));
        }

        return new ClaimsPrincipal(new ClaimsIdentity(identityClaims, "Test"));
    }
}
