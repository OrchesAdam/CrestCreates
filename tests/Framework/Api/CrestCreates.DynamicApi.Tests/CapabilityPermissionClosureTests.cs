#nullable enable
using System;
using System.Collections.Generic;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.Core.Abstractions.Identity;
using CrestCreates.Metadata;
using CrestCreates.Metadata.Abstractions;
using CrestCreates.Metadata.Abstractions.Registry;
using CrestCreates.Metadata.DescriptorCapability;
using CrestCreates.Metadata.Registry;
using FluentAssertions;
using Xunit;

namespace CrestCreates.DynamicApi.Tests;

/// <summary>
/// §6 declaration closure: a capability descriptor that declares a permission name outside the
/// frozen catalog fails startup naming the descriptor and the permission; a declared name that the
/// catalog defines passes. Fixtures without an authorization store keep their existing behavior
/// because the map hook only runs when <see cref="IPermissionDefinitionManager"/> is registered.
/// </summary>
public class CapabilityPermissionClosureTests
{
    [Fact]
    public void Declared_permissions_missing_from_the_catalog_fail_closure()
    {
        var registry = BuildRegistry(new CapabilityDescriptor
        {
            Id = "WidgetFeature.WidgetAppService.Create",
            Name = "Create",
            Version = 1,
            Permissions = ["Widget.Create", "Widget.Missing"],
        });
        var definitions = new ProbePermissionDefinitions(contains: false);

        var act = () => CapabilityPermissionClosureValidator.Validate(registry, definitions);

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*closure failed*'Create' v1 -> 'Widget.Create'*",
                "the failure must name the capability and the undeclared permission");
    }

    [Fact]
    public void Declared_permissions_present_in_the_catalog_pass_closure()
    {
        var registry = BuildRegistry(new CapabilityDescriptor
        {
            Id = "WidgetFeature.WidgetAppService.Create",
            Name = "Create",
            Version = 1,
            Permissions = ["Widget.Create"],
        });
        var definitions = new ProbePermissionDefinitions(contains: true);

        var act = () => CapabilityPermissionClosureValidator.Validate(registry, definitions);

        act.Should().NotThrow();
    }

    private static CapabilityRegistry BuildRegistry(params CapabilityDescriptor[] descriptors)
    {
        var registry = new CapabilityRegistry(new RegistryValidationEngine<CapabilityDescriptor>(
            Array.Empty<IRegistryValidator<CapabilityDescriptor>>()));
        registry.Build([new FixedProvider(descriptors)]);
        return registry;
    }

    private sealed class FixedProvider(IReadOnlyList<CapabilityDescriptor> descriptors)
        : IDescriptorProvider<CapabilityDescriptor>
    {
        public IReadOnlyList<CapabilityDescriptor> GetDescriptors() => descriptors;
    }

    private sealed class ProbePermissionDefinitions(bool contains) : IPermissionDefinitionManager
    {
        public PermissionDefinition Get(string name) => throw new NotSupportedException();

        public PermissionDefinition? GetOrNull(string name) => null;

        public bool Contains(PermissionName name) => contains;

        public IEnumerable<PermissionDefinition> GetPermissions() => Array.Empty<PermissionDefinition>();

        public IEnumerable<PermissionGroupDefinition> GetGroups() => Array.Empty<PermissionGroupDefinition>();
    }
}
