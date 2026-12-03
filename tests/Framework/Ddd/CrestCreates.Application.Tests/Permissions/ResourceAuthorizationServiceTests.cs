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

public class ResourceAuthorizationServiceTests
{
    private static readonly ResourceTypeRef AssetType = new("AssetManagement.Asset");
    private static readonly ResourceTypeRef WorkOrderType = new("AssetManagement.WorkOrder");
    private static readonly PermissionName CompleteMaintenance =
        new("AssetManagement.Assets.CompleteMaintenance");
    private static readonly TenantId Tenant = new("tenant-1");

    private readonly StubFrameAccessor _frameAccessor = new();
    private readonly RecordingDecisionSink _decisionSink = new();
    private readonly StubOwnerProvider _ownerProvider = new();

    [Fact]
    public async Task AuthorizeAsync_TenantMode_WhenPermissionGranted_Allows()
    {
        var service = CreateService(context =>
            context.AddResource(AssetType, ResourceDataScopeMode.Tenant));
        _frameAccessor.Frame = CreateTenantFrame(permissions: [CompleteMaintenance]);

        var result = await service.AuthorizeAsync(Request(CompleteMaintenance, Tenant, Asset("asset-1")));

        result.IsAllowed.Should().BeTrue();
        result.Code.Should().Be(ResourceAuthorizationDecisionCode.Allowed);
        _decisionSink.Events.Should().BeEmpty("allowed non-bypass decisions are not audited");
    }

    [Fact]
    public async Task AuthorizeAsync_TenantMode_WhenPermissionMissing_DeniesWithAudit()
    {
        var service = CreateService(context =>
            context.AddResource(AssetType, ResourceDataScopeMode.Tenant));
        _frameAccessor.Frame = CreateTenantFrame();

        var result = await service.AuthorizeAsync(Request(CompleteMaintenance, Tenant, Asset("asset-1")));

        result.IsAllowed.Should().BeFalse();
        result.Code.Should().Be(ResourceAuthorizationDecisionCode.DeniedPermission);
        var auditEvent = _decisionSink.Events.Should().ContainSingle().Subject;
        auditEvent.Kind.Should().Be(PermissionDecisionKind.Denied);
        auditEvent.ResourceDecisionCode.Should().Be(ResourceAuthorizationDecisionCode.DeniedPermission);
        auditEvent.ResourceType.Should().Be(AssetType);
        auditEvent.ResourceId.Should().Be(ResourceId.FromCanonical("asset-1"));
    }

    [Fact]
    public async Task AuthorizeAsync_WhenFrameIsMissing_DeniesNotAuthenticated()
    {
        var service = CreateService(context =>
            context.AddResource(AssetType, ResourceDataScopeMode.Tenant));

        var result = await service.AuthorizeAsync(Request(CompleteMaintenance, Tenant, Asset("asset-1")));

        result.IsAllowed.Should().BeFalse();
        result.Code.Should().Be(ResourceAuthorizationDecisionCode.DeniedNotAuthenticated);
    }

    [Fact]
    public async Task AuthorizeAsync_WhenFrameIsAnonymous_DeniesNotAuthenticated()
    {
        var service = CreateService(context =>
            context.AddResource(AssetType, ResourceDataScopeMode.Tenant));
        _frameAccessor.Frame = ExecutionFrame.CreateAnonymous(Tenant);

        var result = await service.AuthorizeAsync(Request(CompleteMaintenance, Tenant, Asset("asset-1")));

        result.IsAllowed.Should().BeFalse();
        result.Code.Should().Be(ResourceAuthorizationDecisionCode.DeniedNotAuthenticated);
    }

    [Fact]
    public async Task AuthorizeAsync_SuperAdmin_BypassesUnregisteredTypeAndAudits()
    {
        var service = CreateService(_ => { });
        _frameAccessor.Frame = CreateTenantFrame(isSuperAdmin: true);

        var result = await service.AuthorizeAsync(Request(CompleteMaintenance, Tenant, Asset("asset-1")));

        result.IsAllowed.Should().BeTrue();
        result.Code.Should().Be(ResourceAuthorizationDecisionCode.SuperAdminBypass);
        var auditEvent = _decisionSink.Events.Should().ContainSingle().Subject;
        auditEvent.Kind.Should().Be(PermissionDecisionKind.SuperAdminBypass);
        auditEvent.ResourceDecisionCode.Should().Be(ResourceAuthorizationDecisionCode.SuperAdminBypass);
    }

    [Fact]
    public async Task AuthorizeAsync_UnregisteredResourceType_DeniesFailClosed()
    {
        var service = CreateService(_ => { });
        _frameAccessor.Frame = CreateTenantFrame(permissions: [CompleteMaintenance]);

        var result = await service.AuthorizeAsync(Request(CompleteMaintenance, Tenant, Asset("asset-1")));

        result.IsAllowed.Should().BeFalse();
        result.Code.Should().Be(ResourceAuthorizationDecisionCode.DeniedResourceTypeNotRegistered);
    }

    [Fact]
    public async Task AuthorizeAsync_WhenResourceTenantDiffersFromFrame_DeniesTenantMismatch()
    {
        var service = CreateService(context =>
            context.AddResource(AssetType, ResourceDataScopeMode.Tenant));
        _frameAccessor.Frame = CreateTenantFrame(permissions: [CompleteMaintenance]);

        var result = await service.AuthorizeAsync(
            Request(CompleteMaintenance, new TenantId("tenant-2"), Asset("asset-1")));

        result.IsAllowed.Should().BeFalse();
        result.Code.Should().Be(ResourceAuthorizationDecisionCode.DeniedTenantMismatch);
    }

    [Fact]
    public async Task AuthorizeAsync_HostContext_WithNullResourceTenant_AppliesTenantMode()
    {
        var service = CreateService(context =>
            context.AddResource(AssetType, ResourceDataScopeMode.Tenant));
        _frameAccessor.Frame = CreateHostFrame(permissions: [CompleteMaintenance]);

        var result = await service.AuthorizeAsync(Request(CompleteMaintenance, tenantId: null, Asset("asset-1")));

        result.IsAllowed.Should().BeTrue();
        result.Code.Should().Be(ResourceAuthorizationDecisionCode.Allowed);
    }

    [Fact]
    public async Task AuthorizeAsync_OwnerMode_WhenOwnerMatchesSubject_Allows()
    {
        _ownerProvider.Owner = new SubjectId("user-1");
        var service = CreateService(context =>
            context.AddResource(AssetType, ResourceDataScopeMode.Owner)
                .WithOwnerProvider<StubOwnerProvider>());
        _frameAccessor.Frame = CreateTenantFrame(permissions: [CompleteMaintenance]);

        var result = await service.AuthorizeAsync(Request(CompleteMaintenance, Tenant, Asset("asset-1")));

        result.IsAllowed.Should().BeTrue();
        result.Code.Should().Be(ResourceAuthorizationDecisionCode.Allowed);
        _ownerProvider.Calls.Should().Be(1);
    }

    [Fact]
    public async Task AuthorizeAsync_OwnerMode_WhenOwnerDiffers_DeniesOwnerMismatch()
    {
        _ownerProvider.Owner = new SubjectId("user-2");
        var service = CreateService(context =>
            context.AddResource(AssetType, ResourceDataScopeMode.Owner)
                .WithOwnerProvider<StubOwnerProvider>());
        _frameAccessor.Frame = CreateTenantFrame(permissions: [CompleteMaintenance]);

        var result = await service.AuthorizeAsync(Request(CompleteMaintenance, Tenant, Asset("asset-1")));

        result.IsAllowed.Should().BeFalse();
        result.Code.Should().Be(ResourceAuthorizationDecisionCode.DeniedOwnerMismatch);
    }

    [Fact]
    public async Task AuthorizeAsync_OwnerMode_WhenProviderFindsNoOwner_DeniesOwnerMismatch()
    {
        _ownerProvider.Owner = null;
        var service = CreateService(context =>
            context.AddResource(AssetType, ResourceDataScopeMode.Owner)
                .WithOwnerProvider<StubOwnerProvider>());
        _frameAccessor.Frame = CreateTenantFrame(permissions: [CompleteMaintenance]);

        var result = await service.AuthorizeAsync(Request(CompleteMaintenance, Tenant, Asset("asset-1")));

        result.IsAllowed.Should().BeFalse();
        result.Code.Should().Be(ResourceAuthorizationDecisionCode.DeniedOwnerMismatch);
    }

    [Fact]
    public async Task AuthorizeAsync_OwnerMode_WhenPermissionMissing_DeniesWithoutProviderCall()
    {
        _ownerProvider.Owner = new SubjectId("user-1");
        var service = CreateService(context =>
            context.AddResource(AssetType, ResourceDataScopeMode.Owner)
                .WithOwnerProvider<StubOwnerProvider>());
        _frameAccessor.Frame = CreateTenantFrame();

        var result = await service.AuthorizeAsync(Request(CompleteMaintenance, Tenant, Asset("asset-1")));

        result.IsAllowed.Should().BeFalse();
        result.Code.Should().Be(ResourceAuthorizationDecisionCode.DeniedPermission);
        _ownerProvider.Calls.Should().Be(0, "the action permission gates before any owner lookup");
    }

    [Fact]
    public async Task AuthorizeAsync_AclMode_DeniesFailClosedUntilStoreLands()
    {
        var service = CreateService(context =>
            context.AddResource(AssetType, ResourceDataScopeMode.Acl));
        _frameAccessor.Frame = CreateTenantFrame(permissions: [CompleteMaintenance]);

        var result = await service.AuthorizeAsync(Request(CompleteMaintenance, Tenant, Asset("asset-1")));

        result.IsAllowed.Should().BeFalse();
        result.Code.Should().Be(ResourceAuthorizationDecisionCode.DeniedByAcl);
    }

    [Fact]
    public async Task AuthorizeAsync_PolicyMode_DeniesFailClosedWithoutRegisteredPolicy()
    {
        var service = CreateService(context =>
            context.AddResource(AssetType, ResourceDataScopeMode.Policy));
        _frameAccessor.Frame = CreateTenantFrame(permissions: [CompleteMaintenance]);

        var result = await service.AuthorizeAsync(Request(CompleteMaintenance, Tenant, Asset("asset-1")));

        result.IsAllowed.Should().BeFalse();
        result.Code.Should().Be(ResourceAuthorizationDecisionCode.DeniedByPolicy);
    }

    [Fact]
    public async Task AuthorizeManyAsync_ResultsAlignWithSingleDecisions()
    {
        var service = CreateService(context =>
        {
            context.AddResource(AssetType, ResourceDataScopeMode.Tenant);
            context.AddResource(WorkOrderType, ResourceDataScopeMode.Acl);
        });
        _frameAccessor.Frame = CreateTenantFrame(permissions: [CompleteMaintenance]);
        var resources = new[]
        {
            Asset("asset-1"),
            WorkOrder("work-order-1"),
            Asset("asset-2")
        };

        var results = await service.AuthorizeManyAsync(
            new ResourceAuthorizationBatchRequest(CompleteMaintenance, Tenant, resources));

        results.Should().HaveCount(3);
        results.Select(result => result.Code).Should().Equal(
            ResourceAuthorizationDecisionCode.Allowed,
            ResourceAuthorizationDecisionCode.DeniedByAcl,
            ResourceAuthorizationDecisionCode.Allowed);
        _decisionSink.Events.Should().ContainSingle(
            "batch decisions aggregate into one audit event instead of one per resource");
    }

    [Fact]
    public async Task AuthorizeManyAsync_WhenSuperAdmin_AllBypassWithSingleAudit()
    {
        var service = CreateService(context =>
            context.AddResource(AssetType, ResourceDataScopeMode.Tenant));
        _frameAccessor.Frame = CreateTenantFrame(isSuperAdmin: true);
        var resources = new[] { Asset("asset-1"), Asset("asset-2") };

        var results = await service.AuthorizeManyAsync(
            new ResourceAuthorizationBatchRequest(CompleteMaintenance, Tenant, resources));

        results.Should().OnlyContain(result =>
            result.IsAllowed && result.Code == ResourceAuthorizationDecisionCode.SuperAdminBypass);
        var auditEvent = _decisionSink.Events.Should().ContainSingle().Subject;
        auditEvent.Kind.Should().Be(PermissionDecisionKind.SuperAdminBypass);
        auditEvent.ResourceType.Should().BeNull("batch audit does not name a single resource");
    }

    [Fact]
    public async Task AuthorizeManyAsync_WhenEmpty_ReturnsEmpty()
    {
        var service = CreateService(context =>
            context.AddResource(AssetType, ResourceDataScopeMode.Tenant));
        _frameAccessor.Frame = CreateTenantFrame(permissions: [CompleteMaintenance]);

        var results = await service.AuthorizeManyAsync(
            new ResourceAuthorizationBatchRequest(CompleteMaintenance, Tenant, Array.Empty<ResourceRef>()));

        results.Should().BeEmpty();
        _decisionSink.Events.Should().BeEmpty();
    }

    [Fact]
    public async Task AuthorizeAsync_WhenDecisionSinkFails_KeepsTheDecision()
    {
        var service = CreateService(context =>
            context.AddResource(AssetType, ResourceDataScopeMode.Tenant));
        _frameAccessor.Frame = CreateTenantFrame();
        _decisionSink.Failure = new InvalidOperationException("audit store unavailable");

        var result = await service.AuthorizeAsync(Request(CompleteMaintenance, Tenant, Asset("asset-1")));

        result.IsAllowed.Should().BeFalse(
            "decision audit is observability and must never flip a denial into an error or allow");
        result.Code.Should().Be(ResourceAuthorizationDecisionCode.DeniedPermission);
    }

    [Fact]
    public async Task AuthorizeAsync_WhenOwnerProviderFails_PropagatesNeverAllows()
    {
        _ownerProvider.Failure = new InvalidOperationException("owner store unavailable");
        var service = CreateService(context =>
            context.AddResource(AssetType, ResourceDataScopeMode.Owner)
                .WithOwnerProvider<StubOwnerProvider>());
        _frameAccessor.Frame = CreateTenantFrame(permissions: [CompleteMaintenance]);

        var authorize = () => service.AuthorizeAsync(Request(CompleteMaintenance, Tenant, Asset("asset-1")));

        await authorize.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*owner store unavailable*");
    }

    private CrestCreates.Authorization.ResourceAuthorizationService CreateService(
        Action<IResourceAuthorizationDefinitionContext> define)
    {
        var registry = new CrestCreates.Authorization.ResourceAuthorizationRegistry(
            new IResourceAuthorizationDefinitionProvider[] { new DelegateDefinitionProvider(define) });
        var services = new ServiceCollection();
        services.AddSingleton(_ownerProvider);
        var serviceProvider = services.BuildServiceProvider();

        return new CrestCreates.Authorization.ResourceAuthorizationService(
            _frameAccessor,
            registry,
            serviceProvider,
            _decisionSink,
            TimeProvider.System,
            NullLogger<CrestCreates.Authorization.ResourceAuthorizationService>.Instance);
    }

    private static ResourceAuthorizationRequest Request(
        PermissionName permission,
        TenantId? tenantId,
        ResourceRef resource)
        => new(permission, tenantId, resource);

    private static ResourceRef Asset(string id)
        => new(AssetType, ResourceId.FromCanonical(id));

    private static ResourceRef WorkOrder(string id)
        => new(WorkOrderType, ResourceId.FromCanonical(id));

    private static ExecutionFrame CreateTenantFrame(
        bool isSuperAdmin = false,
        PermissionName[]? permissions = null)
        => new(
            isAuthenticated: true,
            isSuperAdmin: isSuperAdmin,
            subjectId: new SubjectId("user-1"),
            tenantId: Tenant,
            subjectTenantId: Tenant,
            authenticationProvider: null,
            roleNames: Array.Empty<string>(),
            roleIds: Array.Empty<RoleId>(),
            providerRoleKeys: Array.Empty<ProviderRoleKey>(),
            permissions: permissions ?? Array.Empty<PermissionName>());

    private static ExecutionFrame CreateHostFrame(PermissionName[]? permissions = null)
        => new(
            isAuthenticated: true,
            isSuperAdmin: false,
            subjectId: new SubjectId("user-1"),
            tenantId: null,
            subjectTenantId: null,
            authenticationProvider: null,
            roleNames: Array.Empty<string>(),
            roleIds: Array.Empty<RoleId>(),
            providerRoleKeys: Array.Empty<ProviderRoleKey>(),
            permissions: permissions ?? Array.Empty<PermissionName>());

    private sealed class DelegateDefinitionProvider(Action<IResourceAuthorizationDefinitionContext> define)
        : IResourceAuthorizationDefinitionProvider
    {
        public void Define(IResourceAuthorizationDefinitionContext context) => define(context);
    }

    private sealed class StubOwnerProvider : IResourceOwnerProvider
    {
        public int Calls { get; private set; }

        public SubjectId? Owner { get; set; }

        public Exception? Failure { get; set; }

        public Task<SubjectId?> FindOwnerAsync(
            ResourceRef resource,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            if (Failure is not null)
            {
                throw Failure;
            }

            return Task.FromResult(Owner);
        }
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

        public Exception? Failure { get; set; }

        public Task RecordAsync(
            PermissionDecisionAuditEvent auditEvent,
            CancellationToken cancellationToken = default)
        {
            if (Failure is not null)
            {
                throw Failure;
            }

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
