using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Xunit;

namespace CrestCreates.DependencyBoundaries.Tests;

/// <summary>
/// Guards the R1 resource-authorization contract: instance-level decisions have a single entry
/// point (<see cref="CrestCreates.Authorization.Abstractions.IResourceAuthorizationService"/>),
/// the owner provider port is consumed only by the kernel, and resource types are declared
/// through composition-time providers into a registry that is frozen — no runtime registration,
/// no reflection-driven definition building.
/// </summary>
public class ResourceAuthorizationArchitectureTests
{
    private static readonly Lazy<IReadOnlyList<(string Relative, string Text)>> s_sources =
        new(LoadActiveProductionSources);

    [Fact]
    public void RES01_OwnerProvider_HasASingleConsumptionPoint()
    {
        var allowed = new[]
        {
            "src/Framework/Infrastructure/CrestCreates.Authorization.Abstractions/IResourceOwnerProvider.cs",
            "src/Framework/Infrastructure/CrestCreates.Authorization.Abstractions/ResourceAuthorizationDefinition.cs",
            "src/Framework/Infrastructure/CrestCreates.Authorization/ResourceAuthorizationService.cs"
        };

        var actual = s_sources.Value
            .Where(source => source.Text.Contains("IResourceOwnerProvider", StringComparison.Ordinal))
            .Select(source => source.Relative)
            .OrderBy(relative => relative, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(allowed.OrderBy(relative => relative, StringComparer.Ordinal), actual);
    }

    [Fact]
    public void RES02_ResourceService_HasASingleImplementation()
    {
        var allowed = new[]
        {
            "src/Framework/Infrastructure/CrestCreates.Authorization/ResourceAuthorizationService.cs"
        };

        var actual = s_sources.Value
            .Where(source => source.Text.Contains(": IResourceAuthorizationService", StringComparison.Ordinal))
            .Select(source => source.Relative)
            .OrderBy(relative => relative, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(allowed.OrderBy(relative => relative, StringComparer.Ordinal), actual);
    }

    [Fact]
    public void RES03_ResourceAuthorizationRegistry_IsFrozenAtComposition()
    {
        var registryFile = "src/Framework/Infrastructure/CrestCreates.Authorization/ResourceAuthorizationRegistry.cs";
        var allowedConsumers = new[]
        {
            registryFile,
            "src/Framework/Infrastructure/CrestCreates.Authorization/AuthorizationServiceCollectionExtensions.cs",
            "src/Framework/Infrastructure/CrestCreates.Authorization/ResourceAuthorizationService.cs"
        };

        var actualConsumers = s_sources.Value
            .Where(source => source.Text.Contains("ResourceAuthorizationRegistry", StringComparison.Ordinal))
            .Select(source => source.Relative)
            .OrderBy(relative => relative, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(allowedConsumers.OrderBy(relative => relative, StringComparer.Ordinal), actualConsumers);

        var definitionBuilders = s_sources.Value
            .Where(source => source.Text.Contains("new ResourceAuthorizationDefinition(", StringComparison.Ordinal))
            .Select(source => source.Relative)
            .ToArray();

        Assert.Equal(
            new[]
            {
                "src/Framework/Infrastructure/CrestCreates.Authorization.Abstractions/ResourceAuthorizationDefinition.cs"
            },
            definitionBuilders);
    }

    [Fact]
    public void RES04_Registry_ExposesNoRuntimeMutationSurface()
    {
        var mutators = typeof(CrestCreates.Authorization.ResourceAuthorizationRegistry)
            .GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(method => !method.IsSpecialName)
            .Select(method => method.Name)
            .Where(name => name is not "Find")
            .ToArray();

        Assert.True(
            mutators.Length == 0,
            "the resource registry is frozen after composition; no public registration/mutation methods may exist. Found: "
            + string.Join(", ", mutators));
    }

    [Fact]
    public void RES05_ResourceAclStore_HasASingleConsumptionPoint()
    {
        var allowed = new[]
        {
            "src/Framework/Infrastructure/CrestCreates.Authorization.Abstractions/IResourceAclStore.cs",
            "src/Framework/Infrastructure/CrestCreates.Authorization/ResourceAclStore.cs",
            "src/Framework/Infrastructure/CrestCreates.Authorization/AuthorizationServiceCollectionExtensions.cs",
            "src/Framework/Infrastructure/CrestCreates.Authorization/ResourceAuthorizationService.cs",
            // Documents the evaluation chain (store -> repository) in the sample ACL adapter.
            "samples/AssetManagement/src/CrestCreates.Sample.AssetManagement.Host/AssetResourceAclRepository.cs"
        };

        var actual = s_sources.Value
            .Where(source => source.Text.Contains("IResourceAclStore", StringComparison.Ordinal))
            .Select(source => source.Relative)
            .OrderBy(relative => relative, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(allowed.OrderBy(relative => relative, StringComparer.Ordinal), actual);
    }

    [Fact]
    public void RES06_ResourceAclRepository_ConsumersStayOnTheWhitelist()
    {
        var allowed = new[]
        {
            "src/Framework/Ddd/CrestCreates.Domain/Repositories/Permission/IResourceAclRepository.cs",
            "src/Framework/Infrastructure/CrestCreates.Authorization/ResourceAclStore.cs",
            "src/Framework/Infrastructure/CrestCreates.Authorization/ResourceAclManager.cs",
            "src/Persistence/CrestCreates.Data.EFCore/Repositories/ResourceAclRepository.cs",
            "src/Persistence/CrestCreates.Data.EFCore/Modules/EfCoreOrmModule.cs",
            "src/Platform/CrestCreates.Web/CrestCreatesWebApplicationExtensions.cs",
            "samples/EnterpriseManagement/EnterpriseManagement.EntityFrameworkCore/Modules/EntityFrameworkCoreModule.cs",
            "samples/SaaSHelpdesk/SaaSHelpdesk.EntityFrameworkCore/Modules/EntityFrameworkCoreModule.cs",
            "samples/AssetManagement/src/CrestCreates.Sample.AssetManagement.Host/AssetResourceAclRepository.cs",
            "samples/AssetManagement/src/CrestCreates.Sample.AssetManagement.Host/AssetHostModule.cs"
        };

        var actual = s_sources.Value
            .Where(source => source.Text.Contains("IResourceAclRepository", StringComparison.Ordinal))
            .Select(source => source.Relative)
            .OrderBy(relative => relative, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(allowed.OrderBy(relative => relative, StringComparer.Ordinal), actual);
    }

    [Fact]
    public void RES07_PolicyRegistration_IsFrozenAndCompileTimeClosed()
    {
        var contractFile = "src/Framework/Infrastructure/CrestCreates.Authorization.Abstractions/IResourceAuthorizationPolicy.cs";
        var definitionFile = "src/Framework/Infrastructure/CrestCreates.Authorization.Abstractions/ResourceAuthorizationDefinition.cs";
        var serviceFile = "src/Framework/Infrastructure/CrestCreates.Authorization/ResourceAuthorizationService.cs";
        var diFile = "src/Framework/Infrastructure/CrestCreates.Authorization/AuthorizationServiceCollectionExtensions.cs";
        var sampleDeclarationFile = "samples/EnterpriseManagement/EnterpriseManagement.Application/Authorization/ErpResourceAuthorizationDefinitionProvider.cs";

        var policyConsumers = s_sources.Value
            .Where(source => source.Text.Contains("IResourceAuthorizationPolicy", StringComparison.Ordinal))
            .Select(source => source.Relative)
            .OrderBy(relative => relative, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(
            new[] { contractFile, definitionFile, serviceFile, diFile, sampleDeclarationFile }
                .OrderBy(relative => relative, StringComparer.Ordinal),
            policyConsumers);

        var attributeProviderConsumers = s_sources.Value
            .Where(source => source.Text.Contains("IResourceAttributeProvider", StringComparison.Ordinal))
            .Select(source => source.Relative)
            .OrderBy(relative => relative, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(
            new[] { contractFile, definitionFile, serviceFile, diFile, sampleDeclarationFile }
                .OrderBy(relative => relative, StringComparer.Ordinal),
            attributeProviderConsumers);

        var registrationBuilders = s_sources.Value
            .Where(source => source.Text.Contains("new ResourcePolicyRegistration(", StringComparison.Ordinal))
            .Select(source => source.Relative)
            .ToArray();
        Assert.Equal(new[] { definitionFile }, registrationBuilders);

        // Policy registration is compile-time contribution: the authorization kernel must not scan
        // assemblies or activate types from strings at runtime.
        foreach (var source in s_sources.Value.Where(source =>
                     source.Relative.StartsWith(
                         "src/Framework/Infrastructure/CrestCreates.Authorization", StringComparison.Ordinal)))
        {
            foreach (var token in new[]
                     {
                         "Activator.CreateInstance",
                         "Assembly.GetTypes",
                         "Assembly.Load",
                         "Type.GetType("
                     })
            {
                Assert.False(
                    source.Text.Contains(token, StringComparison.Ordinal),
                    $"{source.Relative} must stay compile-time closed; found '{token}'.");
            }
        }
    }

    private static IReadOnlyList<(string Relative, string Text)> LoadActiveProductionSources()
    {
        var root = TenantIdentityArchitectureTests.FindRepositoryRoot();
        var sources = new List<(string Relative, string Text)>();
        foreach (var topLevel in new[] { "src", "samples" })
        {
            var directory = Path.Combine(root, topLevel);
            if (!Directory.Exists(directory))
            {
                continue;
            }

            foreach (var file in Directory.EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(root, file).Replace(Path.DirectorySeparatorChar, '/');
                if (relative.Split('/').Any(segment =>
                        segment is "bin" or "obj"
                        || segment.EndsWith(".Tests", StringComparison.Ordinal)))
                {
                    continue;
                }

                sources.Add((relative, File.ReadAllText(file)));
            }
        }

        return sources;
    }
}
