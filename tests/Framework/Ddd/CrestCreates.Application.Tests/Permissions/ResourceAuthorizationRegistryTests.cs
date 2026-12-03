using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.Domain.Shared.Permissions;
using FluentAssertions;
using Xunit;

namespace CrestCreates.Application.Tests.Permissions;

public class ResourceAuthorizationRegistryTests
{
    private static readonly ResourceTypeRef AssetType = new("AssetManagement.Asset");

    [Fact]
    public void Constructor_WhenDuplicateResourceType_ThrowsOrdinal()
    {
        var registryBuild = () => new CrestCreates.Authorization.ResourceAuthorizationRegistry(new[]
        {
            new DelegateDefinitionProvider(context =>
                context.AddResource(AssetType, ResourceDataScopeMode.Tenant)),
            new DelegateDefinitionProvider(context =>
                context.AddResource(new ResourceTypeRef("AssetManagement.Asset"), ResourceDataScopeMode.Tenant))
        });

        registryBuild.Should().Throw<InvalidOperationException>()
            .WithMessage("*registered more than once*");
    }

    [Fact]
    public void Constructor_WhenOwnerModeHasNoProvider_Throws()
    {
        var registryBuild = () => new CrestCreates.Authorization.ResourceAuthorizationRegistry(new[]
        {
            new DelegateDefinitionProvider(context =>
                context.AddResource(AssetType, ResourceDataScopeMode.Owner))
        });

        registryBuild.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Constructor_WhenNonOwnerModeDeclaresProvider_Throws()
    {
        var registryBuild = () => new CrestCreates.Authorization.ResourceAuthorizationRegistry(new[]
        {
            new DelegateDefinitionProvider(context =>
                context.AddResource(AssetType, ResourceDataScopeMode.Tenant)
                    .WithOwnerProvider<StubOwnerProvider>())
        });

        registryBuild.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Constructor_WhenOwnerProviderIsNotAnOwnerProvider_Throws()
    {
        var definitionBuild = () => new ResourceAuthorizationDefinition(
            AssetType, ResourceDataScopeMode.Owner, typeof(string));

        definitionBuild.Should().Throw<ArgumentException>()
            .WithMessage($"*{nameof(IResourceOwnerProvider)}*");
    }

    [Fact]
    public void Find_MatchesResourceTypeOrdinal()
    {
        var registry = new CrestCreates.Authorization.ResourceAuthorizationRegistry(new[]
        {
            new DelegateDefinitionProvider(context =>
                context.AddResource(AssetType, ResourceDataScopeMode.Tenant))
        });

        registry.Find(AssetType).Should().NotBeNull();
        registry.Find(new ResourceTypeRef("assetmanagement.asset")).Should().BeNull(
            "resource type matching is ordinal; a casing variant is a different type");
    }

    [Fact]
    public void Definitions_AreOrderedOrdinalAndFrozen()
    {
        var registry = new CrestCreates.Authorization.ResourceAuthorizationRegistry(new[]
        {
            new DelegateDefinitionProvider(context =>
            {
                context.AddResource(new ResourceTypeRef("b.Type"), ResourceDataScopeMode.Tenant);
                context.AddResource(new ResourceTypeRef("A.Type"), ResourceDataScopeMode.Acl);
            })
        });

        registry.Definitions.Select(definition => definition.ResourceType.Value)
            .Should().Equal("A.Type", "b.Type");
    }

    [Fact]
    public void DecisionCodeTable_IsClosedAndStable()
    {
        var codes = Enum.GetNames<ResourceAuthorizationDecisionCode>();
        codes.Should().Equal(
            "Allowed",
            "SuperAdminBypass",
            "DeniedNotAuthenticated",
            "DeniedResourceTypeNotRegistered",
            "DeniedTenantMismatch",
            "DeniedPermission",
            "DeniedOwnerMismatch",
            "DeniedByAcl",
            "DeniedByPolicy",
            "PolicyError");

        Enum.GetValues<ResourceAuthorizationDecisionCode>()
            .Select(code => (int)code)
            .Should().Equal(0, 1, 2, 3, 4, 5, 6, 7, 8, 9);
    }

    [Fact]
    public void Deny_RejectsNonDenialCodes()
    {
        var denyAllowed = () => ResourceAuthorizationResult.Deny(ResourceAuthorizationDecisionCode.Allowed);
        var denyBypass = () => ResourceAuthorizationResult.Deny(ResourceAuthorizationDecisionCode.SuperAdminBypass);

        denyAllowed.Should().Throw<ArgumentOutOfRangeException>();
        denyBypass.Should().Throw<ArgumentOutOfRangeException>();
    }

    private sealed class DelegateDefinitionProvider(Action<IResourceAuthorizationDefinitionContext> define)
        : IResourceAuthorizationDefinitionProvider
    {
        public void Define(IResourceAuthorizationDefinitionContext context) => define(context);
    }

    private sealed class StubOwnerProvider : IResourceOwnerProvider
    {
        public Task<SubjectId?> FindOwnerAsync(
            ResourceRef resource,
            CancellationToken cancellationToken = default)
            => Task.FromResult<SubjectId?>(null);
    }
}
