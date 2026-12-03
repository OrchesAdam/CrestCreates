using System;
using System.Collections.Generic;
using CrestCreates.Core.Abstractions.Identity;
using CrestCreates.Domain.Shared.Permissions;

namespace CrestCreates.Authorization.Abstractions;

/// <summary>
/// A frozen resource-type declaration: the type, its data scope mode, the DI-resolved owner
/// provider for <see cref="ResourceDataScopeMode.Owner"/>, the resource attribute snapshot port
/// and the policy contributions for <see cref="ResourceDataScopeMode.Policy"/>. Definitions are
/// declared through <see cref="IResourceAuthorizationDefinitionProvider"/> at composition time and
/// never change at runtime.
/// </summary>
public sealed class ResourceAuthorizationDefinition
{
    public ResourceAuthorizationDefinition(
        ResourceTypeRef resourceType,
        ResourceDataScopeMode scopeMode,
        Type? ownerProviderType,
        Type? attributeProviderType,
        IReadOnlyList<ResourcePolicyRegistration>? policies)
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

        if (scopeMode == ResourceDataScopeMode.Policy)
        {
            if (attributeProviderType is not null &&
                !typeof(IResourceAttributeProvider).IsAssignableFrom(attributeProviderType))
            {
                throw new ArgumentException(
                    $"Attribute provider '{attributeProviderType.FullName}' does not implement {nameof(IResourceAttributeProvider)}.",
                    nameof(attributeProviderType));
            }
        }
        else
        {
            if (attributeProviderType is not null)
            {
                throw new ArgumentException(
                    "A resource attribute provider is only valid for the Policy scope mode.",
                    nameof(attributeProviderType));
            }

            if (policies is { Count: > 0 })
            {
                throw new ArgumentException(
                    "Resource policies are only valid for the Policy scope mode.", nameof(policies));
            }
        }

        var registrations = new List<ResourcePolicyRegistration>(policies?.Count ?? 0);
        if (policies is not null)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var registration in policies)
            {
                if (registration is null)
                {
                    throw new ArgumentException("Policy registrations cannot contain null.", nameof(policies));
                }

                var key = registration.Permission.RequireValue() + "\u0000" + registration.PolicyType.FullName;
                if (!seen.Add(key))
                {
                    throw new InvalidOperationException(
                        $"Policy '{registration.PolicyType.FullName}' is registered more than once for permission " +
                        $"'{registration.Permission.Value}' on resource type '{resourceType.Value}'.");
                }

                registrations.Add(registration);
            }
        }

        ResourceType = resourceType;
        ScopeMode = scopeMode;
        OwnerProviderType = ownerProviderType;
        AttributeProviderType = attributeProviderType;
        Policies = registrations;
    }

    public ResourceTypeRef ResourceType { get; }

    public ResourceDataScopeMode ScopeMode { get; }

    public Type? OwnerProviderType { get; }

    public Type? AttributeProviderType { get; }

    public IReadOnlyList<ResourcePolicyRegistration> Policies { get; }
}

/// <summary>
/// One frozen policy contribution: the permission it evaluates and the DI-resolved policy type.
/// </summary>
public sealed class ResourcePolicyRegistration
{
    public ResourcePolicyRegistration(PermissionName permission, Type policyType)
    {
        if (permission.IsEmpty)
        {
            throw new ArgumentException("Permission name cannot be empty.", nameof(permission));
        }

        ArgumentNullException.ThrowIfNull(policyType);

        if (!typeof(IResourceAuthorizationPolicy).IsAssignableFrom(policyType))
        {
            throw new ArgumentException(
                $"Policy '{policyType.FullName}' does not implement {nameof(IResourceAuthorizationPolicy)}.",
                nameof(policyType));
        }

        Permission = permission;
        PolicyType = policyType;
    }

    public PermissionName Permission { get; }

    public Type PolicyType { get; }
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
    /// <see cref="ResourceAuthorizationDefinitionBuilder.WithOwnerProvider{TProvider}"/>,
    /// <see cref="ResourceAuthorizationDefinitionBuilder.WithAttributeProvider{TProvider}"/> and
    /// <see cref="ResourceAuthorizationDefinitionBuilder.WithPolicy{TPolicy}"/> refine it.
    /// </summary>
    ResourceAuthorizationDefinitionBuilder AddResource(
        ResourceTypeRef resourceType,
        ResourceDataScopeMode scopeMode);
}

public sealed class ResourceAuthorizationDefinitionBuilder
{
    private Type? _ownerProviderType;
    private Type? _attributeProviderType;
    private readonly List<ResourcePolicyRegistration> _policies = new();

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

    /// <summary>Declares the resource snapshot port; only valid for the Policy scope mode.</summary>
    public ResourceAuthorizationDefinitionBuilder WithAttributeProvider<TProvider>()
        where TProvider : class, IResourceAttributeProvider
    {
        _attributeProviderType = typeof(TProvider);
        return this;
    }

    /// <summary>
    /// Adds one policy for a permission; only valid for the Policy scope mode. Registering the
    /// same policy type twice for the same permission fails the definition build.
    /// </summary>
    public ResourceAuthorizationDefinitionBuilder WithPolicy<TPolicy>(PermissionName permission)
        where TPolicy : class, IResourceAuthorizationPolicy
    {
        _policies.Add(new ResourcePolicyRegistration(permission, typeof(TPolicy)));
        return this;
    }

    public ResourceAuthorizationDefinition Build()
        => new ResourceAuthorizationDefinition(
            ResourceType, ScopeMode, _ownerProviderType, _attributeProviderType, _policies.ToArray());
}
