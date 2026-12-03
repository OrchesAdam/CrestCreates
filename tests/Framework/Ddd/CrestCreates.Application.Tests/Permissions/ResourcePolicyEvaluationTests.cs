using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.Core.Abstractions.Identity;
using CrestCreates.Domain.Shared.Permissions;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CrestCreates.Application.Tests.Permissions;

/// <summary>
/// R3 Policy-mode (ABAC) semantics: policies are consulted only for their declared
/// (resource type, permission) pair, deny wins over allow, and policy or attribute-provider
/// failures — plus cancellations the caller did not request — are fail-closed PolicyError
/// denials, never allows. Caller cancellation always propagates.
/// </summary>
public class ResourcePolicyEvaluationTests
{
    private static readonly ResourceTypeRef WorkOrderType = new("AssetManagement.WorkOrder");
    private static readonly PermissionName CompleteMaintenance = new("AssetManagement.Assets.CompleteMaintenance");
    private static readonly PermissionName Update = new("AssetManagement.Assets.Update");
    private static readonly TenantId Tenant = new("tenant-1");

    private readonly StubFrameAccessor _frameAccessor = new();
    private readonly RecordingDecisionSink _decisionSink = new();
    private readonly StubAclStore _aclStore = new();

    [Fact]
    public async Task AuthorizeAsync_PolicyAllow_AllowsWithoutDenialAudit()
    {
        var policy = new AllowingPolicy();
        var service = CreatePolicyService(
            context => context
                .AddResource(WorkOrderType, ResourceDataScopeMode.Policy)
                .WithPolicy<AllowingPolicy>(CompleteMaintenance),
            services => services.AddSingleton(policy));
        _frameAccessor.Frame = CreateTenantFrame([CompleteMaintenance]);

        var result = await service.AuthorizeAsync(Request(WorkOrder("wo-1")));

        result.IsAllowed.Should().BeTrue();
        result.Code.Should().Be(ResourceAuthorizationDecisionCode.Allowed);
        policy.Calls.Should().Be(1);
        _decisionSink.Events.Should().BeEmpty("allowed non-bypass decisions are not audited");
    }

    [Fact]
    public async Task AuthorizeAsync_PolicyDeny_DeniesByPolicyWithAudit()
    {
        var service = CreatePolicyService(
            context => context
                .AddResource(WorkOrderType, ResourceDataScopeMode.Policy)
                .WithPolicy<DenyingPolicy>(CompleteMaintenance),
            services => services.AddSingleton(new DenyingPolicy()));
        _frameAccessor.Frame = CreateTenantFrame([CompleteMaintenance]);

        var result = await service.AuthorizeAsync(Request(WorkOrder("wo-1")));

        result.IsAllowed.Should().BeFalse();
        result.Code.Should().Be(ResourceAuthorizationDecisionCode.DeniedByPolicy);
        var auditEvent = _decisionSink.Events.Should().ContainSingle().Subject;
        auditEvent.Kind.Should().Be(PermissionDecisionKind.Denied);
        auditEvent.ResourceDecisionCode.Should().Be(ResourceAuthorizationDecisionCode.DeniedByPolicy);
    }

    [Fact]
    public async Task AuthorizeAsync_PolicyRegisteredForAnotherPermission_IsNotConsulted()
    {
        var policy = new AllowingPolicy();
        var service = CreatePolicyService(
            context => context
                .AddResource(WorkOrderType, ResourceDataScopeMode.Policy)
                .WithPolicy<AllowingPolicy>(Update),
            services => services.AddSingleton(policy));
        _frameAccessor.Frame = CreateTenantFrame([CompleteMaintenance, Update]);

        var result = await service.AuthorizeAsync(Request(WorkOrder("wo-1")));

        result.Code.Should().Be(
            ResourceAuthorizationDecisionCode.DeniedByPolicy,
            "policies are bound to their declared permission, never to the whole resource type");
        policy.Calls.Should().Be(0);
    }

    [Fact]
    public async Task AuthorizeAsync_WhenPolicyThrows_DeniesPolicyError()
    {
        var service = CreatePolicyService(
            context => context
                .AddResource(WorkOrderType, ResourceDataScopeMode.Policy)
                .WithPolicy<ThrowingPolicy>(CompleteMaintenance),
            services => services.AddSingleton(new ThrowingPolicy()));
        _frameAccessor.Frame = CreateTenantFrame([CompleteMaintenance]);

        var result = await service.AuthorizeAsync(Request(WorkOrder("wo-1")));

        result.IsAllowed.Should().BeFalse("a policy failure is fail-closed, never an allow or an exception");
        result.Code.Should().Be(ResourceAuthorizationDecisionCode.PolicyError);
        _decisionSink.Events.Should().ContainSingle()
            .Which.ResourceDecisionCode.Should().Be(ResourceAuthorizationDecisionCode.PolicyError);
    }

    [Fact]
    public async Task AuthorizeAsync_WhenPolicyThrowsAfterAnAllow_DeniesPolicyError()
    {
        var service = CreatePolicyService(
            context => context
                .AddResource(WorkOrderType, ResourceDataScopeMode.Policy)
                .WithPolicy<AllowingPolicy>(CompleteMaintenance)
                .WithPolicy<ThrowingPolicy>(CompleteMaintenance),
            services =>
            {
                services.AddSingleton(new AllowingPolicy());
                services.AddSingleton(new ThrowingPolicy());
            });
        _frameAccessor.Frame = CreateTenantFrame([CompleteMaintenance]);

        var result = await service.AuthorizeAsync(Request(WorkOrder("wo-1")));

        result.IsAllowed.Should().BeFalse();
        result.Code.Should().Be(ResourceAuthorizationDecisionCode.PolicyError);
    }

    [Fact]
    public async Task AuthorizeAsync_WhenOneOfManyPoliciesDenies_DeniesByPolicy()
    {
        var service = CreatePolicyService(
            context => context
                .AddResource(WorkOrderType, ResourceDataScopeMode.Policy)
                .WithPolicy<AllowingPolicy>(CompleteMaintenance)
                .WithPolicy<DenyingPolicy>(CompleteMaintenance),
            services =>
            {
                services.AddSingleton(new AllowingPolicy());
                services.AddSingleton(new DenyingPolicy());
            });
        _frameAccessor.Frame = CreateTenantFrame([CompleteMaintenance]);

        var result = await service.AuthorizeAsync(Request(WorkOrder("wo-1")));

        result.IsAllowed.Should().BeFalse("deny priority: one policy denial beats any number of allows");
        result.Code.Should().Be(ResourceAuthorizationDecisionCode.DeniedByPolicy);
    }

    [Fact]
    public async Task AuthorizeAsync_WhenPolicyReturnsUndefinedVerdict_DeniesPolicyError()
    {
        var service = CreatePolicyService(
            context => context
                .AddResource(WorkOrderType, ResourceDataScopeMode.Policy)
                .WithPolicy<UndefinedVerdictPolicy>(CompleteMaintenance),
            services => services.AddSingleton(new UndefinedVerdictPolicy()));
        _frameAccessor.Frame = CreateTenantFrame([CompleteMaintenance]);

        var result = await service.AuthorizeAsync(Request(WorkOrder("wo-1")));

        result.Code.Should().Be(
            ResourceAuthorizationDecisionCode.PolicyError,
            "the verdict table is closed; an out-of-range value is a contract violation, not an allow");
    }

    [Fact]
    public async Task AuthorizeAsync_WhenPolicyCancelsWithoutCallerCancellation_DeniesPolicyError()
    {
        var service = CreatePolicyService(
            context => context
                .AddResource(WorkOrderType, ResourceDataScopeMode.Policy)
                .WithPolicy<SelfCancellingPolicy>(CompleteMaintenance),
            services => services.AddSingleton(new SelfCancellingPolicy()));
        _frameAccessor.Frame = CreateTenantFrame([CompleteMaintenance]);

        var result = await service.AuthorizeAsync(Request(WorkOrder("wo-1")));

        result.Code.Should().Be(ResourceAuthorizationDecisionCode.PolicyError);
    }

    [Fact]
    public async Task AuthorizeAsync_WhenCallerCancels_PropagatesCancellation()
    {
        var service = CreatePolicyService(
            context => context
                .AddResource(WorkOrderType, ResourceDataScopeMode.Policy)
                .WithPolicy<WaitingPolicy>(CompleteMaintenance),
            services => services.AddSingleton(new WaitingPolicy()));
        _frameAccessor.Frame = CreateTenantFrame([CompleteMaintenance]);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var authorize = () => service.AuthorizeAsync(Request(WorkOrder("wo-1")), cancellation.Token);

        await FluentActions.Awaiting(authorize).Should().ThrowAsync<OperationCanceledException>(
            "caller cancellation is cooperative signalling, not an authorization decision");
        _decisionSink.Events.Should().BeEmpty();
    }

    [Fact]
    public async Task AuthorizeAsync_WhenPolicyNotRegisteredInDi_DeniesPolicyError()
    {
        var service = CreatePolicyService(
            context => context
                .AddResource(WorkOrderType, ResourceDataScopeMode.Policy)
                .WithPolicy<AllowingPolicy>(CompleteMaintenance));
        _frameAccessor.Frame = CreateTenantFrame([CompleteMaintenance]);

        var result = await service.AuthorizeAsync(Request(WorkOrder("wo-1")));

        result.Code.Should().Be(
            ResourceAuthorizationDecisionCode.PolicyError,
            "a declared but unresolvable policy is a fail-closed composition gap");
    }

    [Fact]
    public async Task AuthorizeAsync_AttributeProvider_HandsTheTypedSnapshotToThePolicy()
    {
        var provider = new StubAttributeProvider { Snapshot = new WorkOrderSnapshot("Draft", 3) };
        var policy = new RecordingPolicy();
        var service = CreatePolicyService(
            context => context
                .AddResource(WorkOrderType, ResourceDataScopeMode.Policy)
                .WithAttributeProvider<StubAttributeProvider>()
                .WithPolicy<RecordingPolicy>(CompleteMaintenance),
            services =>
            {
                services.AddSingleton(provider);
                services.AddSingleton(policy);
            });
        _frameAccessor.Frame = CreateTenantFrame([CompleteMaintenance]);

        var result = await service.AuthorizeAsync(Request(WorkOrder("wo-1")));

        result.IsAllowed.Should().BeTrue();
        provider.Calls.Should().Be(1);
        policy.LastContext.Should().NotBeNull();
        policy.LastContext!.ResourceSnapshot.Should().BeOfType<WorkOrderSnapshot>()
            .Which.Should().Be(new WorkOrderSnapshot("Draft", 3));
    }

    [Fact]
    public async Task AuthorizeAsync_WithoutAttributeProvider_PassesNullSnapshot()
    {
        var policy = new RecordingPolicy();
        var service = CreatePolicyService(
            context => context
                .AddResource(WorkOrderType, ResourceDataScopeMode.Policy)
                .WithPolicy<RecordingPolicy>(CompleteMaintenance),
            services => services.AddSingleton(policy));
        _frameAccessor.Frame = CreateTenantFrame([CompleteMaintenance]);

        var result = await service.AuthorizeAsync(Request(WorkOrder("wo-1")));

        result.IsAllowed.Should().BeTrue();
        policy.LastContext!.ResourceSnapshot.Should().BeNull();
    }

    [Fact]
    public async Task AuthorizeAsync_WhenAttributeProviderFails_DeniesPolicyErrorWithoutEvaluatingPolicies()
    {
        var provider = new StubAttributeProvider { Failure = new InvalidOperationException("snapshot store down") };
        var policy = new AllowingPolicy();
        var service = CreatePolicyService(
            context => context
                .AddResource(WorkOrderType, ResourceDataScopeMode.Policy)
                .WithAttributeProvider<StubAttributeProvider>()
                .WithPolicy<AllowingPolicy>(CompleteMaintenance),
            services =>
            {
                services.AddSingleton(provider);
                services.AddSingleton(policy);
            });
        _frameAccessor.Frame = CreateTenantFrame([CompleteMaintenance]);

        var result = await service.AuthorizeAsync(Request(WorkOrder("wo-1")));

        result.Code.Should().Be(ResourceAuthorizationDecisionCode.PolicyError);
        policy.Calls.Should().Be(0);
    }

    [Fact]
    public async Task AuthorizeAsync_WhenActionPermissionMissing_PolicyIsNotConsulted()
    {
        var policy = new AllowingPolicy();
        var service = CreatePolicyService(
            context => context
                .AddResource(WorkOrderType, ResourceDataScopeMode.Policy)
                .WithPolicy<AllowingPolicy>(CompleteMaintenance),
            services => services.AddSingleton(policy));
        _frameAccessor.Frame = CreateTenantFrame();

        var result = await service.AuthorizeAsync(Request(WorkOrder("wo-1")));

        result.Code.Should().Be(ResourceAuthorizationDecisionCode.DeniedPermission);
        policy.Calls.Should().Be(0, "the L1 action-permission gate runs before any mode evaluation");
    }

    [Fact]
    public async Task AuthorizeAsync_WhenSuperAdmin_PolicyIsNotConsulted()
    {
        var policy = new AllowingPolicy();
        var service = CreatePolicyService(
            context => context
                .AddResource(WorkOrderType, ResourceDataScopeMode.Policy)
                .WithPolicy<AllowingPolicy>(CompleteMaintenance),
            services => services.AddSingleton(policy));
        _frameAccessor.Frame = CreateTenantFrame([CompleteMaintenance], isSuperAdmin: true);

        var result = await service.AuthorizeAsync(Request(WorkOrder("wo-1")));

        result.Code.Should().Be(ResourceAuthorizationDecisionCode.SuperAdminBypass);
        policy.Calls.Should().Be(0, "the super-admin bypass decision lands before the mode branch");
        _decisionSink.Events.Should().ContainSingle()
            .Which.Kind.Should().Be(PermissionDecisionKind.SuperAdminBypass);
    }

    [Fact]
    public async Task AuthorizeAsync_PolicyContext_CarriesTypedFrameFacts()
    {
        var policy = new RecordingPolicy();
        var roleId = new RoleId(Guid.NewGuid());
        var providerRoleKey = new ProviderRoleKey("entra", "maintainer");
        var service = CreatePolicyService(
            context => context
                .AddResource(WorkOrderType, ResourceDataScopeMode.Policy)
                .WithPolicy<RecordingPolicy>(CompleteMaintenance),
            services => services.AddSingleton(policy));
        _frameAccessor.Frame = CreateTenantFrame(
            [CompleteMaintenance], roleIds: [roleId], providerRoleKeys: [providerRoleKey]);

        var result = await service.AuthorizeAsync(Request(WorkOrder("wo-1")));

        result.IsAllowed.Should().BeTrue();
        var policyContext = policy.LastContext!;
        policyContext.SubjectId.Should().Be(new SubjectId("user-1"));
        policyContext.TenantId.Should().Be(Tenant);
        policyContext.Permission.Should().Be(CompleteMaintenance);
        policyContext.Resource.Should().Be(WorkOrder("wo-1"));
        policyContext.RoleIds.Should().Equal(roleId);
        policyContext.ProviderRoleKeys.Should().Equal(providerRoleKey);
    }

    [Fact]
    public async Task AuthorizeManyAsync_PolicyMode_AlignsWithSingleDecisions()
    {
        var service = CreatePolicyService(
            context => context
                .AddResource(WorkOrderType, ResourceDataScopeMode.Policy)
                .WithPolicy<FirstWorkOrderOnlyPolicy>(CompleteMaintenance),
            services => services.AddSingleton(new FirstWorkOrderOnlyPolicy()));
        _frameAccessor.Frame = CreateTenantFrame([CompleteMaintenance]);
        var resources = new[] { WorkOrder("wo-1"), WorkOrder("wo-2") };

        var results = await service.AuthorizeManyAsync(
            new ResourceAuthorizationBatchRequest(CompleteMaintenance, Tenant, resources));

        results.Select(result => result.Code).Should().Equal(
            ResourceAuthorizationDecisionCode.Allowed,
            ResourceAuthorizationDecisionCode.DeniedByPolicy);
        _decisionSink.Events.Should().ContainSingle(
            "batch decisions aggregate into one audit event instead of one per resource");
    }

    private CrestCreates.Authorization.ResourceAuthorizationService CreatePolicyService(
        Action<IResourceAuthorizationDefinitionContext> define,
        Action<IServiceCollection>? register = null)
    {
        var registry = new CrestCreates.Authorization.ResourceAuthorizationRegistry(
            new IResourceAuthorizationDefinitionProvider[] { new DelegateDefinitionProvider(define) });
        var services = new ServiceCollection();
        register?.Invoke(services);
        var serviceProvider = services.BuildServiceProvider();

        return new CrestCreates.Authorization.ResourceAuthorizationService(
            _frameAccessor,
            registry,
            serviceProvider,
            _aclStore,
            _decisionSink,
            TimeProvider.System,
            NullLogger<CrestCreates.Authorization.ResourceAuthorizationService>.Instance);
    }

    private static ResourceAuthorizationRequest Request(ResourceRef resource)
        => new(CompleteMaintenance, Tenant, resource);

    private static ResourceRef WorkOrder(string id)
        => new(WorkOrderType, ResourceId.FromCanonical(id));

    private static ExecutionFrame CreateTenantFrame(
        PermissionName[]? permissions = null,
        bool isSuperAdmin = false,
        RoleId[]? roleIds = null,
        ProviderRoleKey[]? providerRoleKeys = null)
        => new(
            isAuthenticated: true,
            isSuperAdmin: isSuperAdmin,
            subjectId: new SubjectId("user-1"),
            tenantId: Tenant,
            subjectTenantId: Tenant,
            authenticationProvider: null,
            roleNames: Array.Empty<string>(),
            roleIds: roleIds ?? Array.Empty<RoleId>(),
            providerRoleKeys: providerRoleKeys ?? Array.Empty<ProviderRoleKey>(),
            permissions: permissions ?? Array.Empty<PermissionName>());

    private sealed record WorkOrderSnapshot(string Status, int Priority);

    private sealed class DelegateDefinitionProvider(Action<IResourceAuthorizationDefinitionContext> define)
        : IResourceAuthorizationDefinitionProvider
    {
        public void Define(IResourceAuthorizationDefinitionContext context) => define(context);
    }

    private sealed class AllowingPolicy : IResourceAuthorizationPolicy
    {
        public int Calls { get; private set; }

        public Task<ResourcePolicyVerdict> EvaluateAsync(
            ResourcePolicyContext context,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(ResourcePolicyVerdict.Allow);
        }
    }

    private sealed class DenyingPolicy : IResourceAuthorizationPolicy
    {
        public Task<ResourcePolicyVerdict> EvaluateAsync(
            ResourcePolicyContext context,
            CancellationToken cancellationToken = default)
            => Task.FromResult(ResourcePolicyVerdict.Deny);
    }

    private sealed class ThrowingPolicy : IResourceAuthorizationPolicy
    {
        public Task<ResourcePolicyVerdict> EvaluateAsync(
            ResourcePolicyContext context,
            CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("policy exploded");
    }

    private sealed class SelfCancellingPolicy : IResourceAuthorizationPolicy
    {
        public Task<ResourcePolicyVerdict> EvaluateAsync(
            ResourcePolicyContext context,
            CancellationToken cancellationToken = default)
            => throw new OperationCanceledException("the policy gave up on its own");
    }

    private sealed class UndefinedVerdictPolicy : IResourceAuthorizationPolicy
    {
        public Task<ResourcePolicyVerdict> EvaluateAsync(
            ResourcePolicyContext context,
            CancellationToken cancellationToken = default)
            => Task.FromResult((ResourcePolicyVerdict)99);
    }

    private sealed class WaitingPolicy : IResourceAuthorizationPolicy
    {
        public async Task<ResourcePolicyVerdict> EvaluateAsync(
            ResourcePolicyContext context,
            CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return ResourcePolicyVerdict.Allow;
        }
    }

    private sealed class RecordingPolicy : IResourceAuthorizationPolicy
    {
        public ResourcePolicyContext? LastContext { get; private set; }

        public Task<ResourcePolicyVerdict> EvaluateAsync(
            ResourcePolicyContext context,
            CancellationToken cancellationToken = default)
        {
            LastContext = context;
            return Task.FromResult(ResourcePolicyVerdict.Allow);
        }
    }

    private sealed class FirstWorkOrderOnlyPolicy : IResourceAuthorizationPolicy
    {
        public Task<ResourcePolicyVerdict> EvaluateAsync(
            ResourcePolicyContext context,
            CancellationToken cancellationToken = default)
            => Task.FromResult(
                context.Resource.Id == ResourceId.FromCanonical("wo-1")
                    ? ResourcePolicyVerdict.Allow
                    : ResourcePolicyVerdict.Deny);
    }

    private sealed class StubAttributeProvider : IResourceAttributeProvider
    {
        public object? Snapshot { get; set; }

        public Exception? Failure { get; set; }

        public int Calls { get; private set; }

        public Task<object?> FindSnapshotAsync(
            ResourceRef resource,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            if (Failure is not null)
            {
                throw Failure;
            }

            return Task.FromResult(Snapshot);
        }
    }

    private sealed class StubAclStore : IResourceAclStore
    {
        public Task<IReadOnlyList<ResourceAclRecord>> GetEntriesAsync(
            TenantId tenantId,
            ResourceTypeRef resourceType,
            IReadOnlyCollection<ResourceId> resourceIds,
            PermissionName permissionName,
            CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<ResourceAclRecord>>(Array.Empty<ResourceAclRecord>());
    }

    private sealed class StubFrameAccessor : IExecutionFrameAccessor
    {
        public ExecutionFrame? Frame { get; set; }

        public IDisposable Change(ExecutionFrame? frame)
        {
            Frame = frame;
            return new NoopDisposable();
        }
    }

    private sealed class RecordingDecisionSink : IPermissionDecisionAuditSink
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

    private sealed class NoopDisposable : IDisposable
    {
        public void Dispose()
        {
        }
    }
}
