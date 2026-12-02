using System;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Application.Tenants;
using CrestCreates.MultiTenancy.Abstract;
using CrestCreates.Security.Abstractions;
using CrestCreates.Domain.Permission;
using CrestCreates.Domain.Repositories.Permission;
using CrestCreates.MultiTenancy;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Xunit;

namespace CrestCreates.Application.Tests.Tenants;

public class TenantBootstrapperTests
{
    private readonly Mock<IUserRepository> _userRepositoryMock;
    private readonly Mock<IRoleRepository> _roleRepositoryMock;
    private readonly Mock<IPermissionGrantRepository> _permissionGrantRepositoryMock;
    private readonly Mock<IPasswordHasher> _passwordHasherMock;
    private readonly IServiceProvider _serviceProvider;
    private readonly TenantBootstrapper _bootstrapper;
    private readonly TenantInitializationContext _testContext;

    public TenantBootstrapperTests()
    {
        _userRepositoryMock = new Mock<IUserRepository>();
        _roleRepositoryMock = new Mock<IRoleRepository>();
        _permissionGrantRepositoryMock = new Mock<IPermissionGrantRepository>();
        _passwordHasherMock = new Mock<IPasswordHasher>();
        _passwordHasherMock
            .Setup(p => p.HashPassword(It.IsAny<string>()))
            .Returns("hashed-password-123");

        var services = new ServiceCollection();
        services.AddScoped(_ => _userRepositoryMock.Object);
        services.AddScoped(_ => _roleRepositoryMock.Object);
        services.AddScoped(_ => _permissionGrantRepositoryMock.Object);
        services.AddScoped(_ => _passwordHasherMock.Object);
        _serviceProvider = services.BuildServiceProvider();

        var options = Options.Create(new TenantBootstrapOptions
        {
            EnableAutoBootstrap = true
        });

        var loggerMock = new Mock<ILogger<TenantBootstrapper>>();

        _bootstrapper = new TenantBootstrapper(
            _serviceProvider,
            options,
            loggerMock.Object);

        _testContext = new TenantInitializationContext
        {
            TenantId = Guid.NewGuid(),
            TenantName = "TestTenant",
            ConnectionString = null,
            CorrelationId = Guid.NewGuid().ToString("N"),
            RequestedByUserId = null
        };
    }

    [Fact]
    public async Task SeedAsync_WithValidContext_CreatesPlainAdminAndDefaultRole()
    {
        SetupSuccessfulSeeding();

        var result = await _bootstrapper.SeedAsync(_testContext);

        result.Success.Should().BeTrue();

        _userRepositoryMock.Verify(
            r => r.InsertAsync(
                It.Is<User>(u =>
                    u.UserName == "admin" &&
                    !u.IsSuperAdmin &&
                    u.TenantId == _testContext.TenantId.ToString()),
                It.IsAny<CancellationToken>()),
            Times.Once,
            "tenant bootstrap must never create a superadmin; superadmin is a host-bootstrap directory fact");

        _roleRepositoryMock.Verify(
            r => r.InsertAsync(
                It.Is<Role>(role =>
                    role.Name == "Default" &&
                    role.TenantId == _testContext.TenantId.ToString()),
                It.IsAny<CancellationToken>()),
            Times.Once);

        _permissionGrantRepositoryMock.Verify(
            p => p.InsertAsync(It.IsAny<PermissionGrant>(), It.IsAny<CancellationToken>()),
            Times.Never,
            "tenant bootstrap performs no implicit grants; permissions come from explicit directory grants only");
    }

    [Fact]
    public async Task SeedAsync_WhenAdminAndRoleExist_SkipsCreation()
    {
        _userRepositoryMock
            .Setup(r => r.FindByUserNameAsync("admin", _testContext.TenantId.ToString(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new User(Guid.NewGuid(), "admin", "admin@test.local", _testContext.TenantId.ToString()));
        _roleRepositoryMock
            .Setup(r => r.FindByNameAsync("Default", _testContext.TenantId.ToString(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Role(Guid.NewGuid(), "Default", _testContext.TenantId.ToString()));

        var result = await _bootstrapper.SeedAsync(_testContext);

        result.Success.Should().BeTrue();
        _userRepositoryMock.Verify(
            r => r.InsertAsync(It.IsAny<User>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _roleRepositoryMock.Verify(
            r => r.InsertAsync(It.IsAny<Role>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task SeedAsync_WhenDisabled_DoesNotCreateAdminRoleOrPermissions()
    {
        var disabledOptions = Options.Create(new TenantBootstrapOptions
        {
            EnableAutoBootstrap = false
        });

        var disabledBootstrapper = new TenantBootstrapper(
            _serviceProvider,
            disabledOptions,
            Mock.Of<ILogger<TenantBootstrapper>>());

        var result = await disabledBootstrapper.SeedAsync(_testContext);

        result.Success.Should().BeTrue();

        _userRepositoryMock.Verify(
            r => r.InsertAsync(It.IsAny<User>(), It.IsAny<CancellationToken>()),
            Times.Never);

        _roleRepositoryMock.Verify(
            r => r.InsertAsync(It.IsAny<Role>(), It.IsAny<CancellationToken>()),
            Times.Never);

        _permissionGrantRepositoryMock.Verify(
            p => p.InsertAsync(It.IsAny<PermissionGrant>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    private void SetupSuccessfulSeeding()
    {
        _userRepositoryMock
            .Setup(r => r.InsertAsync(It.IsAny<User>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((User user, CancellationToken _) => user);

        _roleRepositoryMock
            .Setup(r => r.InsertAsync(It.IsAny<Role>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Role role, CancellationToken _) => role);
        _roleRepositoryMock
            .Setup(r => r.FindByNameAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Role?)null);

        _permissionGrantRepositoryMock
            .Setup(p => p.InsertAsync(It.IsAny<PermissionGrant>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((PermissionGrant grant, CancellationToken _) => grant);
    }
}
