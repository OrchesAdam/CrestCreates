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
    private readonly StubAclStore _aclStore = new();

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
    public async Task AuthorizeAsync_AclMode_WithoutEntries_DeniesByAcl()
    {
        var service = CreateService(context =>
            context.AddResource(AssetType, ResourceDataScopeMode.Acl));
        _frameAccessor.Frame = CreateTenantFrame(permissions: [CompleteMaintenance]);

        var result = await service.AuthorizeAsync(Request(CompleteMaintenance, Tenant, Asset("asset-1")));

        result.IsAllowed.Should().BeFalse();
        result.Code.Should().Be(ResourceAuthorizationDecisionCode.DeniedByAcl);
        var query = _aclStore.Calls.Should().ContainSingle().Subject;
        query.Tenant.Should().Be(Tenant);
        query.Type.Should().Be(AssetType);
        query.Ids.Should().Equal(ResourceId.FromCanonical("asset-1"));
    }

    [Fact]
    public async Task AuthorizeAsync_AclMode_WithUserAllowEntry_Allows()
    {
        var service = CreateService(context =>
            context.AddResource(AssetType, ResourceDataScopeMode.Acl));
        _frameAccessor.Frame = CreateTenantFrame(permissions: [CompleteMaintenance]);
        _aclStore.Add(Asset("asset-1"), SubjectRef.ForUser("user-1"), ResourceAclEffect.Allow);

        var result = await service.AuthorizeAsync(Request(CompleteMaintenance, Tenant, Asset("asset-1")));

        result.IsAllowed.Should().BeTrue();
        result.Code.Should().Be(ResourceAuthorizationDecisionCode.Allowed);
    }

    [Fact]
    public async Task AuthorizeAsync_AclMode_WithUserDenyEntry_DeniesEvenWhenAllowRowsExistFirst()
    {
        var service = CreateService(context =>
            context.AddResource(AssetType, ResourceDataScopeMode.Acl));
        _frameAccessor.Frame = CreateTenantFrame(permissions: [CompleteMaintenance]);
        var user = SubjectRef.ForUser("user-1");
        _aclStore.Add(Asset("asset-1"), user, ResourceAclEffect.Allow);
        _aclStore.Add(Asset("asset-1"), user, ResourceAclEffect.Deny);

        var result = await service.AuthorizeAsync(Request(CompleteMaintenance, Tenant, Asset("asset-1")));

        result.IsAllowed.Should().BeFalse("a matching user deny beats any allow row regardless of order");
        result.Code.Should().Be(ResourceAuthorizationDecisionCode.DeniedByAcl);
    }

    [Fact]
    public async Task AuthorizeAsync_AclMode_WithRoleAllowEntry_AllowsWhenFrameCarriesTheRole()
    {
        var roleId = new RoleId(Guid.NewGuid());
        var service = CreateService(context =>
            context.AddResource(AssetType, ResourceDataScopeMode.Acl));
        _frameAccessor.Frame = CreateTenantFrame(permissions: [CompleteMaintenance], roleIds: [roleId]);
        _aclStore.Add(Asset("asset-1"), SubjectRef.ForRole(roleId), ResourceAclEffect.Allow);

        var result = await service.AuthorizeAsync(Request(CompleteMaintenance, Tenant, Asset("asset-1")));

        result.IsAllowed.Should().BeTrue();
    }

    [Fact]
    public async Task AuthorizeAsync_AclMode_WithProviderRoleAllowEntry_AllowsWhenFrameCarriesTheKey()
    {
        var providerRole = new ProviderRoleKey("github", "maintainers");
        var service = CreateService(context =>
            context.AddResource(AssetType, ResourceDataScopeMode.Acl));
        _frameAccessor.Frame = CreateTenantFrame(
            permissions: [CompleteMaintenance], providerRoleKeys: [providerRole]);
        _aclStore.Add(Asset("asset-1"), SubjectRef.ForProviderRole(providerRole), ResourceAclEffect.Allow);

        var result = await service.AuthorizeAsync(Request(CompleteMaintenance, Tenant, Asset("asset-1")));

        result.IsAllowed.Should().BeTrue();
    }

    [Theory]
    [InlineData(ResourceAclEffect.Allow, ResourceAuthorizationDecisionCode.DeniedByAcl)]
    [InlineData(ResourceAclEffect.Deny, ResourceAuthorizationDecisionCode.Allowed)]
    public async Task AclMode_SeparatesDirectoryUsersAndProviderSubjectsWithTheSameId(
        ResourceAclEffect userEffect,
        ResourceAuthorizationDecisionCode expected)
    {
        var providerRole = new ProviderRoleKey("portal", "customer");
        var resource = Asset("asset-1");
        var service = CreateService(context => context.AddResource(AssetType, ResourceDataScopeMode.Acl));
        _frameAccessor.Frame = CreateTenantFrame(
            permissions: [CompleteMaintenance], providerRoleKeys: [providerRole], authenticationProvider: "portal");
        _aclStore.Add(resource, SubjectRef.ForUser("user-1"), userEffect);
        if (userEffect == ResourceAclEffect.Deny)
            _aclStore.Add(resource, SubjectRef.ForProviderRole(providerRole), ResourceAclEffect.Allow);

        var single = await service.AuthorizeAsync(Request(CompleteMaintenance, Tenant, resource));
        var batch = await service.AuthorizeManyAsync(new ResourceAuthorizationBatchRequest(
            CompleteMaintenance, Tenant, [resource]));

        single.Code.Should().Be(expected);
        batch.Select(result => result.Code).Should().Equal(expected);
    }

    [Fact]
    public async Task AuthorizeAsync_AclMode_WithRoleAllowEntryForAnotherRole_Denies()
    {
        var service = CreateService(context =>
            context.AddResource(AssetType, ResourceDataScopeMode.Acl));
        _frameAccessor.Frame = CreateTenantFrame(
            permissions: [CompleteMaintenance], roleIds: [new RoleId(Guid.NewGuid())]);
        _aclStore.Add(
            Asset("asset-1"), SubjectRef.ForRole(new RoleId(Guid.NewGuid())), ResourceAclEffect.Allow);

        var result = await service.AuthorizeAsync(Request(CompleteMaintenance, Tenant, Asset("asset-1")));

        result.IsAllowed.Should().BeFalse();
        result.Code.Should().Be(ResourceAuthorizationDecisionCode.DeniedByAcl);
    }

    [Fact]
    public async Task AuthorizeAsync_AclMode_WithHostContext_DeniesWithoutStoreCall()
    {
        var service = CreateService(context =>
            context.AddResource(AssetType, ResourceDataScopeMode.Acl));
        _frameAccessor.Frame = CreateHostFrame(permissions: [CompleteMaintenance]);

        var result = await service.AuthorizeAsync(
            Request(CompleteMaintenance, tenantId: null, Asset("asset-1")));

        result.IsAllowed.Should().BeFalse("ACL rows are tenant truth; a host context has no rows");
        result.Code.Should().Be(ResourceAuthorizationDecisionCode.DeniedByAcl);
        _aclStore.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task AuthorizeAsync_AclMode_WhenStoreFails_PropagatesNeverAllows()
    {
        _aclStore.Failure = new InvalidOperationException("acl store unavailable");
        var service = CreateService(context =>
            context.AddResource(AssetType, ResourceDataScopeMode.Acl));
        _frameAccessor.Frame = CreateTenantFrame(permissions: [CompleteMaintenance]);

        var authorize = () => service.AuthorizeAsync(Request(CompleteMaintenance, Tenant, Asset("asset-1")));

        await authorize.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*acl store unavailable*");
    }

    [Fact]
    public async Task AuthorizeManyAsync_AclMode_PrefetchesOncePerResourceTypeAndDeniesMissingKeys()
    {
        var service = CreateService(context =>
        {
            context.AddResource(AssetType, ResourceDataScopeMode.Acl);
            context.AddResource(WorkOrderType, ResourceDataScopeMode.Acl);
        });
        _frameAccessor.Frame = CreateTenantFrame(permissions: [CompleteMaintenance]);
        var user = SubjectRef.ForUser("user-1");
        _aclStore.Add(Asset("asset-1"), user, ResourceAclEffect.Allow);
        _aclStore.Add(WorkOrder("work-order-1"), user, ResourceAclEffect.Allow);
        var resources = new[]
        {
            Asset("asset-1"),
            Asset("asset-2"),
            WorkOrder("work-order-1")
        };

        var results = await service.AuthorizeManyAsync(
            new ResourceAuthorizationBatchRequest(CompleteMaintenance, Tenant, resources));

        results.Select(result => result.Code).Should().Equal(
            ResourceAuthorizationDecisionCode.Allowed,
            ResourceAuthorizationDecisionCode.DeniedByAcl,
            ResourceAuthorizationDecisionCode.Allowed);
        _aclStore.Calls.Should().HaveCount(2, "one store query per resource-type group");
        _aclStore.Calls.Select(call => call.Type).Should().BeEquivalentTo(new[] { AssetType, WorkOrderType });
        _aclStore.Calls.Single(call => call.Type == AssetType).Ids
            .Should().BeEquivalentTo(new[] { ResourceId.FromCanonical("asset-1"), ResourceId.FromCanonical("asset-2") });
    }

    [Fact]
    public async Task AuthorizeManyAsync_AclMode_PrefetchKeysAreResourceRefsSoIdsNeverCrossTypes()
    {
        var service = CreateService(context =>
        {
            context.AddResource(AssetType, ResourceDataScopeMode.Acl);
            context.AddResource(WorkOrderType, ResourceDataScopeMode.Acl);
        });
        _frameAccessor.Frame = CreateTenantFrame(permissions: [CompleteMaintenance]);
        _aclStore.Add(Asset("shared"), SubjectRef.ForUser("user-1"), ResourceAclEffect.Allow);
        var resources = new[] { Asset("shared"), WorkOrder("shared") };

        var results = await service.AuthorizeManyAsync(
            new ResourceAuthorizationBatchRequest(CompleteMaintenance, Tenant, resources));

        results.Select(result => result.Code).Should().Equal(
            ResourceAuthorizationDecisionCode.Allowed,
            ResourceAuthorizationDecisionCode.DeniedByAcl);
        _aclStore.Calls.Should().HaveCount(2);
    }

    [Fact]
    public async Task AuthorizeManyAsync_AclMode_WhenStoreFails_Propagates()
    {
        _aclStore.Failure = new InvalidOperationException("acl store unavailable");
        var service = CreateService(context =>
            context.AddResource(AssetType, ResourceDataScopeMode.Acl));
        _frameAccessor.Frame = CreateTenantFrame(permissions: [CompleteMaintenance]);

        var authorize = () => service.AuthorizeManyAsync(
            new ResourceAuthorizationBatchRequest(CompleteMaintenance, Tenant, new[] { Asset("asset-1") }));

        await authorize.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*acl store unavailable*");
    }

    [Fact]
    public async Task AuthorizeManyAsync_AclMode_PrefetchIsSkippedWhenTheFrameLacksTheActionPermission()
    {
        var service = CreateService(context =>
            context.AddResource(AssetType, ResourceDataScopeMode.Acl));
        _frameAccessor.Frame = CreateTenantFrame();
        _aclStore.Add(Asset("asset-1"), SubjectRef.ForUser("user-1"), ResourceAclEffect.Allow);

        var results = await service.AuthorizeManyAsync(
            new ResourceAuthorizationBatchRequest(CompleteMaintenance, Tenant, new[] { Asset("asset-1") }));

        results.Should().ContainSingle()
            .Which.Code.Should().Be(ResourceAuthorizationDecisionCode.DeniedPermission);
        _aclStore.Calls.Should().BeEmpty("the L1 permission gate runs before any ACL lookup");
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
            _aclStore,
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
        PermissionName[]? permissions = null,
        RoleId[]? roleIds = null,
        ProviderRoleKey[]? providerRoleKeys = null,
        string? authenticationProvider = null)
        => new(
            isAuthenticated: true,
            isSuperAdmin: isSuperAdmin,
            subjectId: new SubjectId("user-1"),
            tenantId: Tenant,
            subjectTenantId: Tenant,
            authenticationProvider: authenticationProvider,
            roleNames: Array.Empty<string>(),
            roleIds: roleIds ?? Array.Empty<RoleId>(),
            providerRoleKeys: providerRoleKeys ?? Array.Empty<ProviderRoleKey>(),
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

    private sealed class StubAclStore : IResourceAclStore
    {
        public List<(TenantId Tenant, ResourceAclRecord Record)> Rows { get; } = new();

        public List<(TenantId Tenant, ResourceTypeRef Type, IReadOnlyCollection<ResourceId> Ids, PermissionName Permission)> Calls
        {
            get;
        } = new();

        public Exception? Failure { get; set; }

        public void Add(
            ResourceRef resource,
            SubjectRef subject,
            ResourceAclEffect effect,
            PermissionName? permission = null,
            TenantId? tenant = null)
            => Rows.Add((
                tenant ?? Tenant,
                new ResourceAclRecord(resource, permission ?? CompleteMaintenance, subject, effect)));

        public Task<IReadOnlyList<ResourceAclRecord>> GetEntriesAsync(
            TenantId tenantId,
            ResourceTypeRef resourceType,
            IReadOnlyCollection<ResourceId> resourceIds,
            PermissionName permissionName,
            CancellationToken cancellationToken = default)
        {
            if (Failure is not null)
            {
                throw Failure;
            }

            Calls.Add((tenantId, resourceType, resourceIds, permissionName));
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
