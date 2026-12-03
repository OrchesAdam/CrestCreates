using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.Domain.Shared.Permissions;

namespace CrestCreates.Authorization;

/// <summary>
/// Frozen build of the resource-type registry. Aggregates every
/// <see cref="IResourceAuthorizationDefinitionProvider"/> once at startup, rejects duplicate
/// resource types (ordinal), and then exposes read-only indexes. There is no runtime registration
/// or mutation path.
/// </summary>
public sealed class ResourceAuthorizationRegistry
{
    private readonly IReadOnlyDictionary<string, ResourceAuthorizationDefinition> _definitions;
    private readonly IReadOnlyList<ResourceAuthorizationDefinition> _orderedDefinitions;

    public ResourceAuthorizationRegistry(IEnumerable<IResourceAuthorizationDefinitionProvider> providers)
    {
        ArgumentNullException.ThrowIfNull(providers);

        var context = new ResourceAuthorizationDefinitionContext();
        foreach (var provider in providers)
        {
            provider.Define(context);
        }

        var index = new Dictionary<string, ResourceAuthorizationDefinition>(StringComparer.Ordinal);
        foreach (var definition in context.GetDefinitions())
        {
            var key = definition.ResourceType.RequireValue();
            if (!index.TryAdd(key, definition))
            {
                throw new InvalidOperationException(
                    $"Resource type '{key}' is registered more than once.");
            }
        }

        _definitions = index;
        _orderedDefinitions = Array.AsReadOnly(index.Values
            .OrderBy(definition => definition.ResourceType.Value, StringComparer.Ordinal)
            .ToArray());
    }

    public IReadOnlyList<ResourceAuthorizationDefinition> Definitions => _orderedDefinitions;

    public ResourceAuthorizationDefinition? Find(ResourceTypeRef resourceType)
        => resourceType.IsEmpty
            ? null
            : _definitions.GetValueOrDefault(resourceType.RequireValue());
}

internal sealed class ResourceAuthorizationDefinitionContext : IResourceAuthorizationDefinitionContext
{
    private readonly List<ResourceAuthorizationDefinitionBuilder> _builders = new();

    public ResourceAuthorizationDefinitionBuilder AddResource(
        ResourceTypeRef resourceType,
        ResourceDataScopeMode scopeMode)
    {
        if (resourceType.IsEmpty)
        {
            throw new ArgumentException("Resource type cannot be empty.", nameof(resourceType));
        }

        if (!Enum.IsDefined(scopeMode))
        {
            throw new ArgumentOutOfRangeException(
                nameof(scopeMode), scopeMode, "Unknown resource data scope mode.");
        }

        var builder = new ResourceAuthorizationDefinitionBuilder(resourceType, scopeMode);
        _builders.Add(builder);
        return builder;
    }

    public IReadOnlyList<ResourceAuthorizationDefinition> GetDefinitions()
        => _builders.Select(builder => builder.Build()).ToArray();
}

internal sealed class ResourceAuthorizationRegistryStartupValidator(
    ResourceAuthorizationRegistry registry,
    IServiceProviderIsService registeredServices) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        foreach (var definition in registry.Definitions)
        {
            EnsureRegistered(definition, definition.OwnerProviderType);
            EnsureRegistered(definition, definition.AttributeProviderType);
            foreach (var policy in definition.Policies)
            {
                EnsureRegistered(definition, policy.PolicyType);
            }
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private void EnsureRegistered(ResourceAuthorizationDefinition definition, Type? serviceType)
    {
        if (serviceType is not null && !registeredServices.IsService(serviceType))
        {
            throw new InvalidOperationException(
                $"Authorization service '{serviceType.FullName}' for resource '{definition.ResourceType}' is not registered.");
        }
    }
}
