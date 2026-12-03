using CrestCreates.Authorization.Abstractions;
using CrestCreates.Core.Abstractions.Identity;
using CrestCreates.Domain.Shared.Permissions;

namespace CrestCreates.Authorization.AotHost;

/// <summary>
/// Fixture-only implementations of the kernel ports: a mutable frame holder, an in-memory ACL
/// store, an owner provider, an attribute provider and policies. None of them is part of the
/// platform; the gate exercises the real registry and the real evaluator on top of them.
/// </summary>
public sealed class FixtureFrameAccessor : IExecutionFrameAccessor
{
    public ExecutionFrame? Frame { get; set; }

    public IDisposable Change(ExecutionFrame? frame)
    {
        Frame = frame;
        return NoopScope.Instance;
    }

    private sealed class NoopScope : IDisposable
    {
        public static readonly NoopScope Instance = new();

        public void Dispose()
        {
        }
    }
}

public sealed class FixtureDecisionSink : IPermissionDecisionAuditSink
{
    public List<PermissionDecisionAuditEvent> Events { get; } = new();

    public Task RecordAsync(
        PermissionDecisionAuditEvent auditEvent,
        CancellationToken cancellationToken = default)
    {
        Events.Add(auditEvent);
        return Task.CompletedTask;
    }
}

public sealed class FixtureServiceProvider : IServiceProvider
{
    private readonly Dictionary<Type, object> _services = new();

    public void Register(Type serviceType, object instance) => _services[serviceType] = instance;

    public object? GetService(Type serviceType) => _services.GetValueOrDefault(serviceType);
}

public sealed class FixtureAclStore : IResourceAclStore
{
    public List<(TenantId Tenant, ResourceAclRecord Record)> Rows { get; } = new();

    public Task<IReadOnlyList<ResourceAclRecord>> GetEntriesAsync(
        TenantId tenantId,
        ResourceTypeRef resourceType,
        IReadOnlyCollection<ResourceId> resourceIds,
        PermissionName permissionName,
        CancellationToken cancellationToken = default)
    {
        IReadOnlyList<ResourceAclRecord> entries = Rows
            .Where(row => row.Tenant == tenantId &&
                          row.Record.Resource.Type == resourceType &&
                          resourceIds.Contains(row.Record.Resource.Id) &&
                          row.Record.PermissionName == permissionName)
            .Select(row => row.Record)
            .ToList();
        return Task.FromResult(entries);
    }
}

public sealed class FixtureOwnerProvider : IResourceOwnerProvider
{
    public SubjectId? Owner { get; set; }

    public Task<SubjectId?> FindOwnerAsync(
        ResourceRef resource,
        CancellationToken cancellationToken = default)
        => Task.FromResult(Owner);
}

public sealed record PolicySnapshot(string Queue);

public sealed class FixtureAttributeProvider : IResourceAttributeProvider
{
    public object? Snapshot { get; set; } = new PolicySnapshot("team-a");

    public int Calls { get; private set; }

    public Task<object?> FindSnapshotAsync(
        ResourceRef resource,
        CancellationToken cancellationToken = default)
    {
        Calls++;
        return Task.FromResult(Snapshot);
    }
}

public sealed class FailingAttributeProvider : IResourceAttributeProvider
{
    public Task<object?> FindSnapshotAsync(
        ResourceRef resource,
        CancellationToken cancellationToken = default)
        => throw new InvalidOperationException("attribute store unavailable");
}

public sealed class DelegateDefinitionProvider(Action<IResourceAuthorizationDefinitionContext> define)
    : IResourceAuthorizationDefinitionProvider
{
    public void Define(IResourceAuthorizationDefinitionContext context) => define(context);
}

/// <summary>
/// ABAC policy over the typed snapshot and the frame's role facts: the queue must match the
/// maintainer's queue. This is code — no rule DSL and no reflection.
/// </summary>
public sealed class QueuePolicy(RoleId maintainerRole) : IResourceAuthorizationPolicy
{
    public int Calls { get; private set; }

    public ResourcePolicyContext? LastContext { get; private set; }

    public Task<ResourcePolicyVerdict> EvaluateAsync(
        ResourcePolicyContext context,
        CancellationToken cancellationToken = default)
    {
        Calls++;
        LastContext = context;
        var memberOfQueue = context.RoleIds.Contains(maintainerRole);
        var snapshotMatches = context.ResourceSnapshot is PolicySnapshot { Queue: "team-a" };
        return Task.FromResult(memberOfQueue && snapshotMatches
            ? ResourcePolicyVerdict.Allow
            : ResourcePolicyVerdict.Deny);
    }
}

public sealed class AlwaysAllowPolicy : IResourceAuthorizationPolicy
{
    public Task<ResourcePolicyVerdict> EvaluateAsync(
        ResourcePolicyContext context,
        CancellationToken cancellationToken = default)
        => Task.FromResult(ResourcePolicyVerdict.Allow);
}

public sealed class AlwaysDenyPolicy : IResourceAuthorizationPolicy
{
    public Task<ResourcePolicyVerdict> EvaluateAsync(
        ResourcePolicyContext context,
        CancellationToken cancellationToken = default)
        => Task.FromResult(ResourcePolicyVerdict.Deny);
}

public sealed class ThrowingPolicy : IResourceAuthorizationPolicy
{
    public Task<ResourcePolicyVerdict> EvaluateAsync(
        ResourcePolicyContext context,
        CancellationToken cancellationToken = default)
        => throw new InvalidOperationException("policy exploded");
}
