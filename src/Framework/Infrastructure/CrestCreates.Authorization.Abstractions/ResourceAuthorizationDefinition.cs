using System;
using CrestCreates.Domain.Shared.Permissions;

namespace CrestCreates.Authorization.Abstractions;

/// <summary>
/// A frozen resource-type declaration: the type, its data scope mode and — for
/// <see cref="ResourceDataScopeMode.Owner"/> — the DI-resolved owner provider. Definitions are
/// declared through <see cref="IResourceAuthorizationDefinitionProvider"/> at composition time and
/// never change at runtime.
/// </summary>
public sealed class ResourceAuthorizationDefinition
{
    public ResourceAuthorizationDefinition(
        ResourceTypeRef resourceType,
        ResourceDataScopeMode scopeMode,
        Type? ownerProviderType)
    {
        if (resourceType.IsEmpty)
        {
            throw new ArgumentException("Resource type cannot be empty.", nameof(resourceType));
        }

        if (scopeMode == ResourceDataScopeMode.Owner)
        {
            if (ownerProviderType is null)
            {
                throw new ArgumentException(
                    "The Owner scope mode requires an owner provider.", nameof(ownerProviderType));
            }

            if (!typeof(IResourceOwnerProvider).IsAssignableFrom(ownerProviderType))
            {
                throw new ArgumentException(
                    $"Owner provider '{ownerProviderType.FullName}' does not implement {nameof(IResourceOwnerProvider)}.",
                    nameof(ownerProviderType));
            }
        }
        else if (ownerProviderType is not null)
        {
            throw new ArgumentException(
                "An owner provider is only valid for the Owner scope mode.", nameof(ownerProviderType));
        }

        if (!Enum.IsDefined(scopeMode))
        {
            throw new ArgumentOutOfRangeException(nameof(scopeMode), scopeMode, "Unknown resource data scope mode.");
        }

        ResourceType = resourceType;
        ScopeMode = scopeMode;
        OwnerProviderType = ownerProviderType;
    }

    public ResourceTypeRef ResourceType { get; }

    public ResourceDataScopeMode ScopeMode { get; }

    public Type? OwnerProviderType { get; }
}

/// <summary>
/// Declares resource types for instance-level authorization. Providers run once while the
/// registry freezes at startup; duplicate resource types fail the build of the registry.
/// </summary>
public interface IResourceAuthorizationDefinitionProvider
{
    void Define(IResourceAuthorizationDefinitionContext context);
}

public interface IResourceAuthorizationDefinitionContext
{
    /// <summary>
    /// Declares one resource type. The returned builder is already registered with the context;
    /// <see cref="ResourceAuthorizationDefinitionBuilder.WithOwnerProvider{TProvider}"/> refines it.
    /// </summary>
    ResourceAuthorizationDefinitionBuilder AddResource(
        ResourceTypeRef resourceType,
        ResourceDataScopeMode scopeMode);
}

public sealed class ResourceAuthorizationDefinitionBuilder
{
    private Type? _ownerProviderType;

    public ResourceAuthorizationDefinitionBuilder(
        ResourceTypeRef resourceType,
        ResourceDataScopeMode scopeMode)
    {
        ResourceType = resourceType;
        ScopeMode = scopeMode;
    }

    public ResourceTypeRef ResourceType { get; }

    public ResourceDataScopeMode ScopeMode { get; }

    public ResourceAuthorizationDefinitionBuilder WithOwnerProvider<TProvider>()
        where TProvider : class, IResourceOwnerProvider
    {
        _ownerProviderType = typeof(TProvider);
        return this;
    }

    public ResourceAuthorizationDefinition Build()
        => new ResourceAuthorizationDefinition(ResourceType, ScopeMode, _ownerProviderType);
}
