#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CrestCreates.Application.Contracts.Interfaces;
using CrestCreates.Application.Permissions;
using CrestCreates.Authorization;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.Core.Abstractions.Identity;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;

namespace CrestCreates.Application.Tests.Permissions;

/// <summary>
/// §6: the frozen permission catalog aggregates the two declaration channels once, validates the
/// name grammar and duplicate definitions at build time, and answers ordinal name existence. The
/// management catalog surface exposes the groups with their assignable scopes.
/// </summary>
public class PermissionCatalogTests
{
    [Fact]
    public void Build_sorts_groups_and_permissions_and_contains_is_ordinal()
    {
        var catalog = PermissionCatalog.Build(
        [
            new StaticProvider(context =>
            {
                var beta = context.AddGroup("Beta", "Beta group");
                beta.AddPermission("beta.Write");
                var alpha = context.AddGroup("Alpha", "Alpha group");
                alpha.AddPermission("Alpha.Create");
                alpha.AddPermission("Alpha.Search");
            }),
        ]);

        catalog.Groups.Select(group => group.Name).Should().Equal("Alpha", "Beta");
        catalog.Permissions.Select(permission => permission.Name)
            .Should().Equal("Alpha.Create", "Alpha.Search", "beta.Write");

        catalog.Contains(new PermissionName(" Alpha.Create ")).Should().BeTrue(
            "the typed name trims before the ordinal lookup");
        catalog.Contains(new PermissionName("alpha.create")).Should().BeFalse(
            "permission names compare ordinal, never case-insensitive");
    }

    [Fact]
    public void Duplicate_permission_names_across_groups_fail_the_build()
    {
        var act = () => PermissionCatalog.Build(
        [
            new StaticProvider(context =>
            {
                context.AddGroup("One", "One").AddPermission("Shared.Read");
                context.AddGroup("Two", "Two").AddPermission("Shared.Read");
            }),
        ]);

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*'Shared.Read'*defined more than once*");
    }

    [Theory]
    [InlineData("1st.bad")]
    [InlineData("bad..two")]
    [InlineData("bad name")]
    [InlineData(".leading")]
    [InlineData("trailing.")]
    public void Invalid_names_fail_the_build(string name)
    {
        var act = () => PermissionCatalog.Build(
        [
            new StaticProvider(context => context.AddGroup("Group", "Group").AddPermission(name)),
        ]);

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*violates the catalog grammar*");
    }

    [Fact]
    public void Name_grammar_bounds_each_segment_and_the_total_length()
    {
        PermissionCatalog.IsValidName(new string('a', 64)).Should().BeTrue();
        PermissionCatalog.IsValidName(new string('a', 65)).Should().BeFalse();

        var fourLongSegments = string.Join('.', Enumerable.Repeat(new string('a', 64), 4));
        fourLongSegments.Length.Should().Be(259);
        PermissionCatalog.IsValidName(fourLongSegments).Should().BeFalse(
            "the total length may not exceed 256 characters");

        var exactly256 = string.Join('.', new string('a', 64), new string('a', 64), new string('a', 64), new string('a', 61));
        exactly256.Length.Should().Be(256);
        PermissionCatalog.IsValidName(exactly256).Should().BeTrue();
    }

    [Fact]
    public async Task Catalog_app_service_lists_groups_with_assignable_scope_and_checks_read()
    {
        var manager = new PermissionDefinitionManager(
        [
            new StaticProvider(context =>
            {
                var group = context.AddGroup("System", "System");
                group.AddPermission(
                    "System.ManageSuperAdmin",
                    "Manage super admin",
                    assignableScopes: PermissionAssignableScopes.HostOnly);
                group.AddPermission("System.View", "View");
            }),
        ]);
        var checker = new Mock<IPermissionChecker>(MockBehavior.Strict);
        checker.Setup(check => check.CheckAsync(new PermissionName(PermissionManagementPermissions.Read)))
            .Returns(Task.CompletedTask);
        var service = new PermissionCatalogAppService(manager, checker.Object);

        var result = await service.GetCatalogAsync();

        result.Should().ContainSingle();
        var groupDto = result[0];
        groupDto.Name.Should().Be("System");
        groupDto.DisplayName.Should().Be("System");
        groupDto.Permissions.Select(item => item.Name)
            .Should().Equal("System.ManageSuperAdmin", "System.View");
        groupDto.Permissions.Single(item => item.Name == "System.ManageSuperAdmin")
            .AssignableScopes.Should().Be(nameof(PermissionAssignableScopes.HostOnly));
        groupDto.Permissions.Single(item => item.Name == "System.View")
            .AssignableScopes.Should().Be(nameof(PermissionAssignableScopes.Both));
        checker.VerifyAll();
    }

    [Fact]
    public async Task Catalog_app_service_propagates_the_denied_permission_check()
    {
        var manager = new PermissionDefinitionManager(Array.Empty<IPermissionDefinitionProvider>());
        var checker = new Mock<IPermissionChecker>();
        checker.Setup(check => check.CheckAsync(It.IsAny<PermissionName>()))
            .ThrowsAsync(new UnauthorizedAccessException("denied"));
        var service = new PermissionCatalogAppService(manager, checker.Object);

        var act = async () => await service.GetCatalogAsync();

        await act.Should().ThrowAsync<UnauthorizedAccessException>();
    }

    [Fact]
    public void AddPermissionManagement_registers_the_catalog_app_service()
    {
        var services = new ServiceCollection();
        services.AddCrestAuthorization();
        services.AddPermissionManagement();

        services.Where(descriptor => descriptor.ServiceType == typeof(IPermissionCatalogAppService))
            .Should().ContainSingle()
            .Which.ImplementationType.Should().Be(typeof(PermissionCatalogAppService));
    }

    private sealed class StaticProvider(Action<IPermissionDefinitionContext> define) : IPermissionDefinitionProvider
    {
        public void Define(IPermissionDefinitionContext context) => define(context);
    }
}
