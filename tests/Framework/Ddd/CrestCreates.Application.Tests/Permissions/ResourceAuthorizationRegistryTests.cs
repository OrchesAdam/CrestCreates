using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Authorization;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.Core.Abstractions.Identity;
using CrestCreates.Domain.Shared.Permissions;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace CrestCreates.Application.Tests.Permissions;

public class ResourceAuthorizationRegistryTests
{
    private static readonly ResourceTypeRef AssetType = new("AssetManagement.Asset");
    private static readonly PermissionName Maintenance = new("AssetManagement.Assets.CompleteMaintenance");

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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AuthorizationStartupValidatesTheDeclaredOwnerProvider(bool registerProvider)
    {
        var services = new ServiceCollection();
        services.AddCrestAuthorization();
        services.AddSingleton<IResourceAuthorizationDefinitionProvider>(new DelegateDefinitionProvider(
            context => context.AddResource(AssetType, ResourceDataScopeMode.Owner).WithOwnerProvider<StubOwnerProvider>()));
        if (registerProvider)
        {
            services.AddScoped<StubOwnerProvider>();
        }

        using var provider = services.BuildServiceProvider();
        var startup = provider.GetServices<IHostedService>().Single();
        var start = () => startup.StartAsync(CancellationToken.None);
        if (registerProvider)
        {
            await start();
        }
        else
        {
            await start.Should().ThrowAsync<InvalidOperationException>()
                .WithMessage("*StubOwnerProvider*AssetManagement.Asset*");
        }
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
            AssetType, ResourceDataScopeMode.Owner, typeof(string), null, null);

        definitionBuild.Should().Throw<ArgumentException>()
            .WithMessage($"*{nameof(IResourceOwnerProvider)}*");
    }

    [Fact]
    public void Constructor_WhenPolicyModeHasNoPolicy_StaysDeclaredAndFrozen()
    {
        var registry = new CrestCreates.Authorization.ResourceAuthorizationRegistry(new[]
        {
            new DelegateDefinitionProvider(context =>
                context.AddResource(AssetType, ResourceDataScopeMode.Policy))
        });

        var definition = registry.Find(AssetType);
        definition.Should().NotBeNull();
        definition!.Policies.Should().BeEmpty("a missing policy is a runtime denial, not a composition failure");
    }

    [Fact]
    public void Constructor_WhenPolicyModeDeclaresPolicyAndSnapshotPort_KeepsThemFrozen()
    {
        var registry = new CrestCreates.Authorization.ResourceAuthorizationRegistry(new[]
        {
            new DelegateDefinitionProvider(context =>
                context.AddResource(AssetType, ResourceDataScopeMode.Policy)
                    .WithAttributeProvider<StubAttributeProvider>()
                    .WithPolicy<StubPolicy>(Maintenance))
        });

        var definition = registry.Find(AssetType)!;
        definition.AttributeProviderType.Should().Be(typeof(StubAttributeProvider));
        definition.Policies.Should().ContainSingle()
            .Which.Should().Match<ResourcePolicyRegistration>(registration =>
                registration.Permission == Maintenance && registration.PolicyType == typeof(StubPolicy));
    }

    [Fact]
    public void Constructor_WhenDuplicatePolicyForSamePermission_Throws()
    {
        var definitionBuild = () => new ResourceAuthorizationDefinition(
            AssetType,
            ResourceDataScopeMode.Policy,
            ownerProviderType: null,
            attributeProviderType: null,
            policies: new[]
            {
                new ResourcePolicyRegistration(Maintenance, typeof(StubPolicy)),
                new ResourcePolicyRegistration(Maintenance, typeof(StubPolicy))
            });

        definitionBuild.Should().Throw<InvalidOperationException>()
            .WithMessage("*registered more than once*");
    }

    [Fact]
    public void Constructor_WhenPolicyDeclaredOnNonPolicyMode_Throws()
    {
        var definitionBuild = () => new ResourceAuthorizationDefinition(
            AssetType,
            ResourceDataScopeMode.Tenant,
            ownerProviderType: null,
            attributeProviderType: null,
            policies: new[] { new ResourcePolicyRegistration(Maintenance, typeof(StubPolicy)) });

        definitionBuild.Should().Throw<ArgumentException>()
            .WithMessage("*Policy scope mode*");
    }

    [Fact]
    public void Constructor_WhenAttributeProviderDeclaredOnNonPolicyMode_Throws()
    {
        var definitionBuild = () => new ResourceAuthorizationDefinition(
            AssetType, ResourceDataScopeMode.Acl, ownerProviderType: null,
            attributeProviderType: typeof(StubAttributeProvider), policies: null);

        definitionBuild.Should().Throw<ArgumentException>()
            .WithMessage("*Policy scope mode*");
    }

    [Fact]
    public void Constructor_WhenPolicyTypeDoesNotImplementContract_Throws()
    {
        var registrationBuild = () => new ResourcePolicyRegistration(Maintenance, typeof(string));

        registrationBuild.Should().Throw<ArgumentException>()
            .WithMessage($"*{nameof(IResourceAuthorizationPolicy)}*");
    }

    [Fact]
    public void Constructor_WhenAttributeProviderDoesNotImplementContract_Throws()
    {
        var definitionBuild = () => new ResourceAuthorizationDefinition(
            AssetType, ResourceDataScopeMode.Policy, ownerProviderType: null,
            attributeProviderType: typeof(string), policies: null);

        definitionBuild.Should().Throw<ArgumentException>()
            .WithMessage($"*{nameof(IResourceAttributeProvider)}*");
    }

    [Fact]
    public void PolicyVerdictTable_IsClosedAndStable()
    {
        Enum.GetNames<ResourcePolicyVerdict>().Should().Equal("Deny", "Allow");
        Enum.GetValues<ResourcePolicyVerdict>()
            .Select(verdict => (int)verdict)
            .Should().Equal(0, 1);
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

    private sealed class StubPolicy : IResourceAuthorizationPolicy
    {
        public Task<ResourcePolicyVerdict> EvaluateAsync(
            ResourcePolicyContext context,
            CancellationToken cancellationToken = default)
            => Task.FromResult(ResourcePolicyVerdict.Allow);
    }

    private sealed class StubAttributeProvider : IResourceAttributeProvider
    {
        public Task<object?> FindSnapshotAsync(
            ResourceRef resource,
            CancellationToken cancellationToken = default)
            => Task.FromResult<object?>(null);
    }
}
