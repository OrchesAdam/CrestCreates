using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.Core.Abstractions.Identity;
using CrestCreates.Domain.Shared.Permissions;
using FluentAssertions;
using CrestCreates.MultiTenancy.Abstract;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace CrestCreates.Application.Tests.Permissions;

public class PermissionCheckerTests
{
    private readonly Mock<IPermissionGrantManager> _permissionGrantManagerMock;
    private readonly Mock<IPermissionRoleResolver> _permissionRoleResolverMock;
    private readonly Mock<ICurrentPrincipalAccessor> _currentPrincipalAccessorMock;
    private readonly Mock<ICurrentUser> _currentUserMock;
    private readonly Mock<ICurrentTenant> _currentTenantMock;
    private readonly CrestCreates.Authorization.PermissionChecker _permissionChecker;

    public PermissionCheckerTests()
    {
        _permissionGrantManagerMock = new Mock<IPermissionGrantManager>();
        _permissionRoleResolverMock = new Mock<IPermissionRoleResolver>();
        _currentPrincipalAccessorMock = new Mock<ICurrentPrincipalAccessor>();
        _currentUserMock = new Mock<ICurrentUser>();
        _currentTenantMock = new Mock<ICurrentTenant>();
        _currentTenantMock.SetupGet(currentTenant => currentTenant.Id).Returns(string.Empty);

        _permissionChecker = new CrestCreates.Authorization.PermissionChecker(
            _permissionGrantManagerMock.Object,
            _permissionRoleResolverMock.Object,
            _currentPrincipalAccessorMock.Object,
            _currentUserMock.Object,
            _currentTenantMock.Object,
            NullLogger<CrestCreates.Authorization.PermissionChecker>.Instance);
    }

    [Fact]
    public async Task IsGrantedAsync_WhenPrincipalIsSuperAdmin_ReturnsTrue()
    {
        var principal = CreatePrincipal("user-1", new[] { "Admin" }, "tenant-1", isSuperAdmin: true);

        var result = await _permissionChecker.IsGrantedAsync(principal, new PermissionName("Books.Delete"));

        result.Should().BeTrue();
        _permissionGrantManagerMock.Verify(
            manager => manager.GetEffectivePermissionsAsync(
                It.IsAny<SubjectId>(),
                It.IsAny<IReadOnlyCollection<RoleId>>(),
                It.IsAny<TenantId?>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task IsGrantedAsync_WhenRolePermissionExists_ReturnsTrue()
    {
        var principal = CreatePrincipal("user-1", new[] { "Librarian" }, "tenant-1");
        _currentTenantMock.SetupGet(currentTenant => currentTenant.Id).Returns("tenant-1");
        var roleId = new RoleId(System.Guid.NewGuid());
        _permissionRoleResolverMock
            .Setup(resolver => resolver.ResolveRoleIdAsync("Librarian", It.IsAny<CancellationToken>()))
            .ReturnsAsync(roleId);

        _permissionGrantManagerMock
            .Setup(manager => manager.GetEffectivePermissionsAsync(
                new SubjectId("user-1"),
                It.Is<IReadOnlyCollection<RoleId>>(roles => roles.SequenceEqual(new[] { roleId })),
                new TenantId("tenant-1"),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { new PermissionName("Books.Edit"), new PermissionName("Books.View") });

        var result = await _permissionChecker.IsGrantedAsync(principal, new PermissionName("Books.Edit"));

        result.Should().BeTrue();
    }

    [Fact]
    public async Task IsGrantedAsync_WhenAuthenticationProviderExists_PassesProviderRoleKeys()
    {
        var principal = CreatePrincipal("customer-1", new[] { "CustomerPortal.ApiKey" }, "tenant-1");
        _currentTenantMock.SetupGet(currentTenant => currentTenant.Id).Returns("tenant-1");
        principal.Identities.Single().AddClaim(new Claim(
            CrestCreates.Authorization.PermissionChecker.AuthenticationProviderClaimType,
            "CustomerApiKey"));
        var providerRoleKey = new ProviderRoleKey("CustomerApiKey", "CustomerPortal.ApiKey");

        _permissionGrantManagerMock
            .Setup(manager => manager.GetEffectivePermissionsAsync(
                new SubjectId("customer-1"),
                It.Is<IReadOnlyCollection<ProviderRoleKey>>(keys => keys.SequenceEqual(new[] { providerRoleKey })),
                new TenantId("tenant-1"),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { new PermissionName("CustomerPortal.Search") });

        (await _permissionChecker.IsGrantedAsync(principal, new PermissionName("CustomerPortal.Search")))
            .Should().BeTrue();
        _permissionRoleResolverMock.Verify(
            resolver => resolver.ResolveRoleIdAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task IsGrantedAsync_WhenAuthenticationProviderIsMalformed_FailsClosed()
    {
        var principal = CreatePrincipal("customer-1", new[] { "CustomerPortal.ApiKey" }, "tenant-1");
        _currentTenantMock.SetupGet(currentTenant => currentTenant.Id).Returns("tenant-1");
        principal.Identities.Single().AddClaim(new Claim(
            CrestCreates.Authorization.PermissionChecker.AuthenticationProviderClaimType,
            "Customer:ApiKey"));

        var result = await _permissionChecker.IsGrantedAsync(principal, new PermissionName("CustomerPortal.Search"));

        result.Should().BeFalse();
        _permissionGrantManagerMock.Verify(
            manager => manager.GetEffectivePermissionsAsync(
                It.IsAny<SubjectId>(),
                It.IsAny<IReadOnlyCollection<ProviderRoleKey>>(),
                It.IsAny<TenantId?>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task IsGrantedAsync_WhenPrincipalIsAnonymous_ReturnsFalse()
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity());

        var result = await _permissionChecker.IsGrantedAsync(principal, new PermissionName("Books.View"));

        result.Should().BeFalse();
    }

    [Fact]
    public async Task IsGrantedAsync_WhenCurrentTenantExists_UsesCurrentTenantInsteadOfClaimTenant()
    {
        var principal = CreatePrincipal("user-1", new[] { "Librarian" }, "tenant-from-claim");
        _currentTenantMock.SetupGet(currentTenant => currentTenant.Id).Returns("tenant-from-context");
        var roleId = new RoleId(System.Guid.NewGuid());
        _permissionRoleResolverMock
            .Setup(resolver => resolver.ResolveRoleIdAsync("Librarian", It.IsAny<CancellationToken>()))
            .ReturnsAsync(roleId);

        _permissionGrantManagerMock
            .Setup(manager => manager.GetEffectivePermissionsAsync(
                new SubjectId("user-1"),
                It.IsAny<IReadOnlyCollection<RoleId>>(),
                new TenantId("tenant-from-context"),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { new PermissionName("Books.View") });

        var result = await _permissionChecker.IsGrantedAsync(principal, new PermissionName("Books.View"));

        result.Should().BeTrue();
    }

    [Fact]
    public async Task IsGrantedAsync_WhenCurrentTenantIsBlank_DoesNotFallBackToTokenTenantClaims()
    {
        var principal = CreatePrincipal("user-1", new[] { "Librarian" }, "tenant-from-claim");
        principal.Identities.Single().AddClaim(new Claim("tenant_id", "tenant-from-claim"));
        principal.Identities.Single().AddClaim(new Claim("TenantId", "tenant-from-claim"));
        _permissionRoleResolverMock
            .Setup(resolver => resolver.ResolveRoleIdAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((RoleId?)null);

        _permissionGrantManagerMock
            .Setup(manager => manager.GetEffectivePermissionsAsync(
                new SubjectId("user-1"),
                It.Is<IReadOnlyCollection<RoleId>>(roles => roles.Count == 0),
                null,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(System.Array.Empty<PermissionName>());

        var result = await _permissionChecker.IsGrantedAsync(principal, new PermissionName("Books.View"));

        result.Should().BeFalse();
        _permissionGrantManagerMock.Verify(
            manager => manager.GetEffectivePermissionsAsync(
                new SubjectId("user-1"),
                It.IsAny<IReadOnlyCollection<RoleId>>(),
                null,
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    private static ClaimsPrincipal CreatePrincipal(
        string userId,
        string[] roles,
        string? tenantId,
        bool isSuperAdmin = false)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, userId),
            new(ClaimTypes.Name, "tester"),
            new("is_super_admin", isSuperAdmin.ToString().ToLowerInvariant())
        };

        if (!string.IsNullOrWhiteSpace(tenantId))
        {
            claims.Add(new Claim("tenantid", tenantId));
        }

        claims.AddRange(roles.Select(roleName => new Claim(ClaimTypes.Role, roleName)));

        return new ClaimsPrincipal(new ClaimsIdentity(claims, "Test"));
    }
}
