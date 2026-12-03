using System.Threading.Tasks;
using CrestCreates.Authorization;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.Core.Abstractions.Identity;
using CrestCreates.Domain.Shared.Permissions;
using CrestCreates.MultiTenancy.Abstract;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace CrestCreates.Application.Tests.Tenants;

public class TenantPermissionScopeValidatorTests
{
    private readonly Mock<ICurrentTenant> _currentTenantMock;
    private readonly Mock<ICurrentUser> _currentUserMock;
    private readonly Mock<ITenantProvider> _tenantProviderMock;
    private readonly TenantPermissionScopeValidator _validator;

    public TenantPermissionScopeValidatorTests()
    {
        _currentTenantMock = new Mock<ICurrentTenant>();
        _currentUserMock = new Mock<ICurrentUser>();
        _tenantProviderMock = new Mock<ITenantProvider>();

        _validator = new TenantPermissionScopeValidator(
            _currentTenantMock.Object,
            _currentUserMock.Object,
            _tenantProviderMock.Object,
            Mock.Of<ILogger<TenantPermissionScopeValidator>>());
    }

    [Fact]
    public async Task ValidateAsync_WithGlobalScope_AlwaysAllows()
    {
        var result = await _validator.ValidateAsync(Grant(PermissionGrantScope.Global));

        result.IsAllowed.Should().BeTrue();
        result.IsSuperAdminOverride.Should().BeFalse();
    }

    [Fact]
    public async Task ValidateAsync_WithAuthenticatedTenantSubjectAndMissingContext_Denies()
    {
        _currentUserMock.Setup(u => u.IsAuthenticated).Returns(true);
        _currentUserMock.Setup(u => u.TenantId).Returns("tenant-a");

        var result = await _validator.ValidateAsync(Grant(PermissionGrantScope.Global));

        result.IsAllowed.Should().BeFalse();
        result.FailureReason.Should().Contain("租户上下文");
    }

    [Fact]
    public async Task ValidateAsync_WithGlobalScopeInTenantContext_Denies()
    {
        _currentUserMock.Setup(u => u.IsSuperAdmin).Returns(false);
        _currentTenantMock.Setup(t => t.Id).Returns("current-tenant");

        var result = await _validator.ValidateAsync(Grant(PermissionGrantScope.Global));

        result.IsAllowed.Should().BeFalse();
        result.FailureReason.Should().Contain("全局权限");
    }

    [Fact]
    public async Task ValidateAsync_WithGlobalScopeInTenantContext_SuperAdminAllowed()
    {
        _currentUserMock.Setup(u => u.IsSuperAdmin).Returns(true);
        _currentTenantMock.Setup(t => t.Id).Returns("current-tenant");

        var result = await _validator.ValidateAsync(Grant(PermissionGrantScope.Global));

        result.IsAllowed.Should().BeTrue();
        result.IsSuperAdminOverride.Should().BeTrue();
    }

    [Fact]
    public async Task ValidateAsync_WithTenantScopeInHostContext_AllowsAuthorizedManagement()
    {
        _currentUserMock.Setup(u => u.IsSuperAdmin).Returns(false);
        _currentUserMock.Setup(u => u.IsAuthenticated).Returns(true);
        _currentUserMock.Setup(u => u.TenantId).Returns((string?)null!);
        _currentTenantMock.Setup(t => t.Id).Returns((string?)null);

        var result = await _validator.ValidateAsync(Grant(PermissionGrantScope.Tenant, "tenant-b"));

        result.IsAllowed.Should().BeTrue();
        result.IsSuperAdminOverride.Should().BeFalse();
    }

    [Fact]
    public async Task ValidateAsync_WithAuthenticatedHostSubjectAndTenantContext_Denies()
    {
        _currentUserMock.Setup(u => u.IsAuthenticated).Returns(true);
        _currentUserMock.Setup(u => u.IsSuperAdmin).Returns(false);
        _currentUserMock.Setup(u => u.TenantId).Returns((string?)null!);
        _currentTenantMock.Setup(t => t.Id).Returns("tenant-a");

        var result = await _validator.ValidateAsync(Grant(PermissionGrantScope.Global));

        result.IsAllowed.Should().BeFalse();
        result.FailureReason.Should().Contain("租户上下文");
    }

    [Fact]
    public async Task ValidateAsync_WithSuperAdminInHostContext_CrossTenantAllowed()
    {
        _currentUserMock.Setup(u => u.IsSuperAdmin).Returns(true);

        var result = await _validator.ValidateAsync(Grant(PermissionGrantScope.Tenant, "different-tenant"));

        result.IsAllowed.Should().BeTrue();
        result.IsSuperAdminOverride.Should().BeTrue();
    }

    [Fact]
    public async Task ValidateAsync_WithSuperAdminBoundToAnotherTenant_Denies()
    {
        _currentUserMock.Setup(u => u.IsSuperAdmin).Returns(true);
        _currentTenantMock.Setup(t => t.Id).Returns("tenant-a");

        var result = await _validator.ValidateAsync(Grant(PermissionGrantScope.Tenant, "different-tenant"));

        result.IsAllowed.Should().BeFalse();
        result.FailureReason.Should().Contain("不属于当前租户");
    }

    [Fact]
    public async Task ValidateAsync_WithSuperAdminBoundToMatchingTenant_AllowsWithoutOverride()
    {
        _currentUserMock.Setup(u => u.IsSuperAdmin).Returns(true);
        _currentTenantMock.Setup(t => t.Id).Returns("tenant-a");

        var result = await _validator.ValidateAsync(Grant(PermissionGrantScope.Tenant, "tenant-a"));

        result.IsAllowed.Should().BeTrue();
        result.IsSuperAdminOverride.Should().BeFalse();
    }

    [Fact]
    public async Task ValidateAsync_WithMatchingTenantId_Allows()
    {
        var tenantId = "test-tenant-id";
        _currentUserMock.Setup(u => u.IsSuperAdmin).Returns(false);
        _currentTenantMock.Setup(t => t.Id).Returns(tenantId);

        var result = await _validator.ValidateAsync(Grant(PermissionGrantScope.Tenant, tenantId));

        result.IsAllowed.Should().BeTrue();
    }

    [Fact]
    public async Task ValidateAsync_WithGuidSpellingVariantTenantId_Allows()
    {
        _currentUserMock.Setup(u => u.IsSuperAdmin).Returns(false);
        _currentTenantMock.Setup(t => t.Id).Returns("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");

        var result = await _validator.ValidateAsync(
            Grant(PermissionGrantScope.Tenant, "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"));

        result.IsAllowed.Should().BeTrue();
    }

    [Fact]
    public async Task ValidateAsync_WithDifferentTenantId_Denies()
    {
        _currentUserMock.Setup(u => u.IsSuperAdmin).Returns(false);
        _currentTenantMock.Setup(t => t.Id).Returns("current-tenant");

        var result = await _validator.ValidateAsync(Grant(PermissionGrantScope.Tenant, "different-tenant"));

        result.IsAllowed.Should().BeFalse();
        result.FailureReason.Should().Contain("不属于当前租户");
    }

    [Fact]
    public async Task ValidateAsync_WithEmptyTenantId_Denies()
    {
        var grant = new PermissionGrantInfo
        {
            PermissionName = new PermissionName("Test.Permission"),
            Subject = SubjectRef.ForRole(new RoleId(System.Guid.Parse("7b1f0a3e-0000-4000-8000-000000000001"))),
            Scope = PermissionGrantScope.Tenant,
            TenantId = default(TenantId)
        };

        var result = await _validator.ValidateAsync(grant);

        result.IsAllowed.Should().BeFalse();
        result.FailureReason.Should().Contain("requires TenantId");
    }

    [Fact]
    public async Task ValidateAsync_WithUndefinedScope_Denies()
    {
        var result = await _validator.ValidateAsync(
            Grant((PermissionGrantScope)42));

        result.IsAllowed.Should().BeFalse();
        result.FailureReason.Should().Contain("Undefined");
    }

    [Fact]
    public async Task CanGrantPermissionToTenantAsync_WithSuperAdmin_AlwaysTrue()
    {
        _currentUserMock.Setup(u => u.IsSuperAdmin).Returns(true);

        var result = await _validator.CanGrantPermissionToTenantAsync(new TenantId("any-tenant"));

        result.Should().BeTrue();
    }

    [Fact]
    public async Task CanGrantPermissionToTenantAsync_WithMatchingTenant_True()
    {
        var tenantId = "test-tenant";
        _currentUserMock.Setup(u => u.IsSuperAdmin).Returns(false);
        _currentTenantMock.Setup(t => t.Id).Returns(tenantId);

        var result = await _validator.CanGrantPermissionToTenantAsync(new TenantId(tenantId));

        result.Should().BeTrue();
    }

    [Fact]
    public async Task CanGrantPermissionToTenantAsync_WithDifferentTenant_False()
    {
        _currentUserMock.Setup(u => u.IsSuperAdmin).Returns(false);
        _currentTenantMock.Setup(t => t.Id).Returns("current-tenant");

        var result = await _validator.CanGrantPermissionToTenantAsync(new TenantId("different-tenant"));

        result.Should().BeFalse();
    }

    private static PermissionGrantInfo Grant(PermissionGrantScope scope, string? tenantId = null) => new()
    {
        PermissionName = new PermissionName("Test.Permission"),
        Subject = SubjectRef.ForRole(new RoleId(System.Guid.Parse("7b1f0a3e-0000-4000-8000-000000000001"))),
        Scope = scope,
        TenantId = tenantId is null ? null : new TenantId(tenantId)
    };
}
