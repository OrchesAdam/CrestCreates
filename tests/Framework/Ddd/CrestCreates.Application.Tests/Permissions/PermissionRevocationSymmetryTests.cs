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
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace CrestCreates.Application.Tests.Permissions;

public class PermissionRevocationSymmetryTests
{
    [Fact]
    public async Task Revoke_ShouldBeObservedByPermissionCheckerImmediately()
    {
        var grants = new List<PermissionGrant>();
        var repository = new Mock<IPermissionGrantRepository>();
        repository
            .Setup(repo => repo.GetListBySubjectAsync(
                It.IsAny<SubjectRef>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((SubjectRef subject, CancellationToken _) => grants
                .Where(grant => grant.ProviderType == subject.Kind &&
                                grant.ProviderKey == subject.CanonicalKey)
                .ToList());
        repository
            .Setup(repo => repo.FindAsync(
                It.IsAny<PermissionName>(),
                It.IsAny<SubjectRef>(),
                It.IsAny<PermissionGrantScope>(),
                It.IsAny<TenantId?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((PermissionName permissionName, SubjectRef subject,
                PermissionGrantScope scope, TenantId? _, CancellationToken __) =>
                grants.FirstOrDefault(grant =>
                    grant.PermissionName == permissionName.RequireValue() &&
                    grant.ProviderType == subject.Kind &&
                    grant.ProviderKey == subject.CanonicalKey &&
                    grant.Scope == scope));
        repository
            .Setup(repo => repo.InsertAsync(It.IsAny<PermissionGrant>(), It.IsAny<CancellationToken>()))
            .Callback<PermissionGrant, CancellationToken>((grant, _) => grants.Add(grant))
            .ReturnsAsync((PermissionGrant grant, CancellationToken _) => grant);
        repository
            .Setup(repo => repo.DeleteAsync(It.IsAny<PermissionGrant>(), It.IsAny<CancellationToken>()))
            .Callback<PermissionGrant, CancellationToken>((grant, _) => grants.Remove(grant))
            .Returns(Task.CompletedTask);

        var tenant = new Mock<ICurrentTenant>();
        tenant.SetupGet(currentTenant => currentTenant.Id).Returns(string.Empty);
        var currentUser = new Mock<ICurrentUser>();
        currentUser.SetupGet(user => user.IsSuperAdmin).Returns(false);
        var validator = new TenantPermissionScopeValidator(
            tenant.Object,
            currentUser.Object,
            new Mock<ITenantProvider>().Object,
            Mock.Of<ILogger<TenantPermissionScopeValidator>>());

        var manager = new PermissionGrantManager(
            repository.Object,
            new PermissionGrantStore(repository.Object, TimeProvider.System),
            validator,
            PermissionKernelTestDefinitions.CreateDefault(),
            Mock.Of<IPermissionGrantAuditSink>(),
            currentUser.Object,
            TimeProvider.System,
            new PermissionEvaluationCache());

        var roleId = new RoleId(Guid.NewGuid());
        var roleResolver = new Mock<IPermissionRoleResolver>();
        roleResolver
            .Setup(resolver => resolver.ResolveRoleIdAsync("Librarian", It.IsAny<CancellationToken>()))
            .ReturnsAsync(roleId);

        var principal = new ClaimsPrincipal(new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.NameIdentifier, "user-1"),
            new Claim(ClaimTypes.Role, "Librarian")
        }, "revocation-authority-test"));
        var accessor = new Mock<ICurrentPrincipalAccessor>();
        accessor.SetupGet(value => value.Principal).Returns(principal);

        var checker = new PermissionChecker(
            manager,
            roleResolver.Object,
            accessor.Object,
            currentUser.Object,
            tenant.Object,
            NullLogger<PermissionChecker>.Instance);

        var grant = new PermissionGrantInfo
        {
            PermissionName = new PermissionName("Books.View"),
            Subject = SubjectRef.ForRole(roleId),
            Scope = PermissionGrantScope.Global
        };

        await manager.GrantAsync(grant);
        (await checker.IsGrantedAsync(new PermissionName("Books.View"))).Should().BeTrue();

        await manager.RevokeAsync(grant);
        (await checker.IsGrantedAsync(new PermissionName("Books.View"))).Should().BeFalse();

        await manager.RevokeAsync(grant);
        grants.Should().BeEmpty();
    }
}
