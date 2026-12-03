using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Authorization;
using CrestCreates.Core.Abstractions.Identity;
using CrestCreates.Domain.Permission;
using CrestCreates.Domain.Repositories.Permission;
using CrestCreates.Domain.Shared.Permissions;
using FluentAssertions;
using Moq;
using Xunit;

namespace CrestCreates.Application.Tests.Permissions;

public class PermissionGrantPurgeServiceTests
{
    private static PermissionGrant Grant(
        string permissionName,
        SubjectRef subject,
        TenantId? tenantId = null)
        => new(
            Guid.NewGuid(),
            new PermissionName(permissionName),
            subject,
            tenantId is null ? PermissionGrantScope.Global : PermissionGrantScope.Tenant,
            tenantId);

    [Fact]
    public async Task PurgeSubjectAsync_DeletesAllSubjectGrantsAndReturnsCount()
    {
        var subject = SubjectRef.ForUser(Guid.NewGuid().ToString("D"));
        var grants = new List<PermissionGrant>
        {
            Grant("Books.View", subject),
            Grant("Books.Create", subject)
        };
        var repository = new Mock<IPermissionGrantRepository>();
        repository
            .Setup(r => r.GetListBySubjectAsync(subject, It.IsAny<CancellationToken>()))
            .ReturnsAsync(grants);
        repository
            .Setup(r => r.DeleteRangeAsync(It.IsAny<IEnumerable<PermissionGrant>>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var purged = await new PermissionGrantPurgeService(repository.Object, new PermissionEvaluationCache())
            .PurgeSubjectAsync(subject);

        purged.Should().Be(2);
        repository.Verify(
            r => r.DeleteRangeAsync(grants, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task PurgeRoleAsync_DelegatesToRoleSubject()
    {
        var roleId = new RoleId(Guid.NewGuid());
        var subject = SubjectRef.ForRole(roleId);
        var grants = new List<PermissionGrant> { Grant("Books.View", subject) };
        var repository = new Mock<IPermissionGrantRepository>();
        repository
            .Setup(r => r.GetListBySubjectAsync(subject, It.IsAny<CancellationToken>()))
            .ReturnsAsync(grants);
        repository
            .Setup(r => r.DeleteRangeAsync(It.IsAny<IEnumerable<PermissionGrant>>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var purged = await new PermissionGrantPurgeService(repository.Object, new PermissionEvaluationCache())
            .PurgeRoleAsync(roleId);

        purged.Should().Be(1);
        repository.Verify(
            r => r.GetListBySubjectAsync(subject, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task PurgeTenantAsync_DeletesTenantScopedGrantsAndReturnsCount()
    {
        var tenantId = new TenantId(Guid.NewGuid().ToString("D"));
        var grants = new List<PermissionGrant>
        {
            Grant("Books.View", SubjectRef.ForUser(Guid.NewGuid().ToString("D")), tenantId),
            Grant("Books.Delete", SubjectRef.ForRole(new RoleId(Guid.NewGuid())), tenantId)
        };
        var repository = new Mock<IPermissionGrantRepository>();
        repository
            .Setup(r => r.GetListByTenantIdAsync(tenantId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(grants);
        repository
            .Setup(r => r.DeleteRangeAsync(It.IsAny<IEnumerable<PermissionGrant>>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var purged = await new PermissionGrantPurgeService(repository.Object, new PermissionEvaluationCache())
            .PurgeTenantAsync(tenantId);

        purged.Should().Be(2);
        repository.Verify(
            r => r.DeleteRangeAsync(grants, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task PurgeTenantAsync_WhenNoRows_IsIdempotentSuccess()
    {
        var tenantId = new TenantId(Guid.NewGuid().ToString("D"));
        var repository = new Mock<IPermissionGrantRepository>();
        repository
            .Setup(r => r.GetListByTenantIdAsync(tenantId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<PermissionGrant>());

        var purged = await new PermissionGrantPurgeService(repository.Object, new PermissionEvaluationCache())
            .PurgeTenantAsync(tenantId);

        purged.Should().Be(0);
        repository.Verify(
            r => r.DeleteRangeAsync(It.IsAny<IEnumerable<PermissionGrant>>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task PurgeSubjectAsync_InvalidatesEvaluationCache()
    {
        var subject = SubjectRef.ForUser(Guid.NewGuid().ToString("D"));
        var cache = new PermissionEvaluationCache();
        var permissions = new[] { new PermissionName("Books.View") };
        var epoch = cache.Epoch;
        var utcNow = DateTimeOffset.UtcNow;
        cache.Set(epoch, "user-1|identity", permissions, utcNow, utcNow.AddMinutes(1));
        cache.TryGet(epoch, "user-1|identity", DateTimeOffset.UtcNow, out _).Should().BeTrue();

        var grants = new List<PermissionGrant> { Grant("Books.View", subject) };
        var repository = new Mock<IPermissionGrantRepository>();
        repository
            .Setup(r => r.GetListBySubjectAsync(subject, It.IsAny<CancellationToken>()))
            .ReturnsAsync(grants);
        repository
            .Setup(r => r.DeleteRangeAsync(It.IsAny<IEnumerable<PermissionGrant>>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        await new PermissionGrantPurgeService(repository.Object, cache)
            .PurgeSubjectAsync(subject);

        cache.TryGet(cache.Epoch, "user-1|identity", DateTimeOffset.UtcNow, out _).Should().BeFalse(
            "purging grants must not leave evaluated permission sets readable");
    }
}
