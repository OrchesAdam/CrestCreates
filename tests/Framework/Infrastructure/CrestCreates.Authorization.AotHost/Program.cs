using CrestCreates.Authorization;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.Authorization.AotHost;
using CrestCreates.Core.Abstractions.Identity;
using CrestCreates.Domain.Shared.Permissions;
using Microsoft.Extensions.Logging.Abstractions;

string? negativeControl = null;
if (args.Length > 0)
{
    if (args.Length != 2 || args[0] != "negative")
    {
        Console.Error.WriteLine(
            "usage: [negative <duplicate-policy|policy-on-tenant-mode|attribute-provider-on-owner-mode>]");
        return 2;
    }

    negativeControl = args[1];
    if (negativeControl is not ("duplicate-policy" or "policy-on-tenant-mode" or "attribute-provider-on-owner-mode"))
    {
        Console.Error.WriteLine($"unknown negative control '{negativeControl}'");
        return 2;
    }
}

if (negativeControl is not null)
{
    return RunNegativeControl(negativeControl);
}

try
{
    return await RunScenariosAsync();
}
catch (InvalidOperationException exception)
{
    Console.Error.WriteLine(exception.Message);
    return 1;
}

static int RunNegativeControl(string control)
{
    var read = new PermissionName("Fixture.Resources.Read");
    var rejected = false;
    try
    {
        _ = new ResourceAuthorizationRegistry(new IResourceAuthorizationDefinitionProvider[]
        {
            new DelegateDefinitionProvider(context =>
            {
                switch (control)
                {
                    case "duplicate-policy":
                        context.AddResource(new ResourceTypeRef("Fixture.NegativeResource"), ResourceDataScopeMode.Policy)
                            .WithPolicy<AlwaysAllowPolicy>(read)
                            .WithPolicy<AlwaysAllowPolicy>(read);
                        break;
                    case "policy-on-tenant-mode":
                        context.AddResource(new ResourceTypeRef("Fixture.NegativeResource"), ResourceDataScopeMode.Tenant)
                            .WithPolicy<AlwaysAllowPolicy>(read);
                        break;
                    case "attribute-provider-on-owner-mode":
                        context.AddResource(new ResourceTypeRef("Fixture.NegativeResource"), ResourceDataScopeMode.Owner)
                            .WithOwnerProvider<FixtureOwnerProvider>()
                            .WithAttributeProvider<FixtureAttributeProvider>();
                        break;
                }
            })
        });
    }
    catch (Exception exception) when (exception is InvalidOperationException or ArgumentException)
    {
        rejected = true;
    }

    if (!rejected)
    {
        Console.Error.WriteLine($"negative control '{control}' did not trip any composition rejection");
        return 3;
    }

    Console.WriteLine($"CRESTCREATES_AUTHORIZATION_NEGATIVE_CONTROL_CAUGHT {control}");
    return 1;
}

static async Task<int> RunScenariosAsync()
{
    var read = new PermissionName("Fixture.Resources.Read");
    var manage = new PermissionName("Fixture.Resources.Manage");
    var tenant = new TenantId("tenant-a");
    var otherTenant = new TenantId("tenant-b");
    var subject = new SubjectId("user-1");
    var otherSubject = new SubjectId("user-2");
    var maintainerRole = new RoleId(Guid.Parse("11111111-1111-1111-1111-111111111111"));

    var tenantType = new ResourceTypeRef("Fixture.TenantResource");
    var ownerType = new ResourceTypeRef("Fixture.OwnerResource");
    var aclType = new ResourceTypeRef("Fixture.AclResource");
    var policyType = new ResourceTypeRef("Fixture.PolicyResource");
    var denyPolicyType = new ResourceTypeRef("Fixture.DenyPolicyResource");
    var errorPolicyType = new ResourceTypeRef("Fixture.ErrorPolicyResource");
    var mixedPolicyType = new ResourceTypeRef("Fixture.MixedPolicyResource");
    var attributeErrorType = new ResourceTypeRef("Fixture.AttributeErrorResource");
    var missingPolicyType = new ResourceTypeRef("Fixture.MissingPolicyResource");
    var unknownType = new ResourceTypeRef("Fixture.UnregisteredResource");

    var frameAccessor = new FixtureFrameAccessor();
    var decisionSink = new FixtureDecisionSink();
    var aclStore = new FixtureAclStore();
    var ownerProvider = new FixtureOwnerProvider();
    var attributeProvider = new FixtureAttributeProvider();
    var queuePolicy = new QueuePolicy(maintainerRole);

    var registry = new ResourceAuthorizationRegistry(new IResourceAuthorizationDefinitionProvider[]
    {
        new DelegateDefinitionProvider(context =>
        {
            context.AddResource(tenantType, ResourceDataScopeMode.Tenant);
            context.AddResource(ownerType, ResourceDataScopeMode.Owner)
                .WithOwnerProvider<FixtureOwnerProvider>();
            context.AddResource(aclType, ResourceDataScopeMode.Acl);
            context.AddResource(policyType, ResourceDataScopeMode.Policy)
                .WithAttributeProvider<FixtureAttributeProvider>()
                .WithPolicy<QueuePolicy>(read);
            context.AddResource(denyPolicyType, ResourceDataScopeMode.Policy)
                .WithPolicy<AlwaysDenyPolicy>(read);
            context.AddResource(errorPolicyType, ResourceDataScopeMode.Policy)
                .WithPolicy<ThrowingPolicy>(read);
            context.AddResource(mixedPolicyType, ResourceDataScopeMode.Policy)
                .WithPolicy<AlwaysAllowPolicy>(read)
                .WithPolicy<AlwaysDenyPolicy>(read);
            context.AddResource(attributeErrorType, ResourceDataScopeMode.Policy)
                .WithAttributeProvider<FailingAttributeProvider>()
                .WithPolicy<QueuePolicy>(read);
            context.AddResource(missingPolicyType, ResourceDataScopeMode.Policy)
                .WithPolicy<QueuePolicy>(manage);
        })
    });

    var services = new FixtureServiceProvider();
    services.Register(typeof(FixtureOwnerProvider), ownerProvider);
    services.Register(typeof(FixtureAttributeProvider), attributeProvider);
    services.Register(typeof(FailingAttributeProvider), new FailingAttributeProvider());
    services.Register(typeof(QueuePolicy), queuePolicy);
    services.Register(typeof(AlwaysAllowPolicy), new AlwaysAllowPolicy());
    services.Register(typeof(AlwaysDenyPolicy), new AlwaysDenyPolicy());
    services.Register(typeof(ThrowingPolicy), new ThrowingPolicy());

    var service = new ResourceAuthorizationService(
        frameAccessor,
        registry,
        services,
        aclStore,
        decisionSink,
        TimeProvider.System,
        NullLogger<ResourceAuthorizationService>.Instance);

    var frame = CreateFrame(tenant, subject, new[] { maintainerRole }, new[] { read, manage });
    frameAccessor.Frame = frame;

    // S1: Tenant mode allows any granted permission inside the tenant.
    var tenantResult = await service.AuthorizeAsync(new ResourceAuthorizationRequest(
        read, tenant, new ResourceRef(tenantType, ResourceId.FromCanonical("t-1"))));
    Require(tenantResult.Code == ResourceAuthorizationDecisionCode.Allowed,
        "Tenant mode must allow a granted subject");
    Console.WriteLine("CRESTCREATES_AUTHORIZATION_TENANT_OK");

    // S2: Owner mode binds the frame subject to the owner provider verdict.
    var ownerResource = new ResourceRef(ownerType, ResourceId.FromCanonical("o-1"));
    ownerProvider.Owner = subject;
    var ownerAllowed = await service.AuthorizeAsync(
        new ResourceAuthorizationRequest(read, tenant, ownerResource));
    Require(ownerAllowed.Code == ResourceAuthorizationDecisionCode.Allowed,
        "Owner mode must allow the declared owner");
    ownerProvider.Owner = otherSubject;
    var ownerDenied = await service.AuthorizeAsync(
        new ResourceAuthorizationRequest(read, tenant, ownerResource));
    Require(ownerDenied.Code == ResourceAuthorizationDecisionCode.DeniedOwnerMismatch,
        "Owner mode must deny a non-owner");
    Console.WriteLine("CRESTCREATES_AUTHORIZATION_OWNER_OK");

    // S3: Acl mode reads tenant rows; a matching user deny beats role allows.
    var aclResource = new ResourceRef(aclType, ResourceId.FromCanonical("a-1"));
    aclStore.Rows.Add((tenant, new ResourceAclRecord(
        aclResource, read, SubjectRef.ForUser(subject), ResourceAclEffect.Allow)));
    var aclAllowed = await service.AuthorizeAsync(
        new ResourceAuthorizationRequest(read, tenant, aclResource));
    Require(aclAllowed.Code == ResourceAuthorizationDecisionCode.Allowed,
        "Acl mode must allow a matching user allow row");
    var portalRole = new ProviderRoleKey("portal", "customer");
    frameAccessor.Frame = CreateFrame(tenant, subject, [], [read],
        providerRoleKeys: [portalRole]);
    var portalRequest = new ResourceAuthorizationRequest(read, tenant, aclResource);
    Require((await service.AuthorizeAsync(portalRequest)).Code == ResourceAuthorizationDecisionCode.DeniedByAcl,
        "a provider subject must not inherit the ACL of a directory user with the same id");
    aclStore.Rows.Add((tenant, new ResourceAclRecord(
        aclResource, read, SubjectRef.ForProviderRole(portalRole), ResourceAclEffect.Allow)));
    Require((await service.AuthorizeAsync(portalRequest)).Code == ResourceAuthorizationDecisionCode.Allowed,
        "a provider subject can use its provider-role ACL");
    frameAccessor.Frame = frame;
    aclStore.Rows.Add((tenant, new ResourceAclRecord(
        aclResource, read, SubjectRef.ForRole(maintainerRole), ResourceAclEffect.Allow)));
    aclStore.Rows.Add((tenant, new ResourceAclRecord(
        aclResource, read, SubjectRef.ForUser(subject), ResourceAclEffect.Deny)));
    var aclBaseline = decisionSink.Events.Count;
    var aclDenied = await service.AuthorizeAsync(
        new ResourceAuthorizationRequest(read, tenant, aclResource));
    Require(aclDenied.Code == ResourceAuthorizationDecisionCode.DeniedByAcl,
        "Acl mode must let a user deny beat role and user allows");
    Require(decisionSink.Events.Count == aclBaseline + 1 &&
            decisionSink.Events[^1].ResourceDecisionCode == ResourceAuthorizationDecisionCode.DeniedByAcl,
        "an Acl denial must be audited with its decision code");
    Console.WriteLine("CRESTCREATES_AUTHORIZATION_ACL_OK");

    // S4: Policy mode evaluates the frozen policy against frame facts and the typed snapshot.
    var policyResource = new ResourceRef(policyType, ResourceId.FromCanonical("p-1"));
    var attributeCalls = attributeProvider.Calls;
    var queueCalls = queuePolicy.Calls;
    var policyAllowed = await service.AuthorizeAsync(
        new ResourceAuthorizationRequest(read, tenant, policyResource));
    Require(policyAllowed.Code == ResourceAuthorizationDecisionCode.Allowed,
        "Policy mode must allow when the policy allows");
    Require(attributeProvider.Calls == attributeCalls + 1,
        "the attribute provider must be consulted once per evaluation");
    Require(queuePolicy.Calls == queueCalls + 1, "the registered policy must run exactly once");
    var policyContext = queuePolicy.LastContext ?? throw new InvalidOperationException(
        "the policy must receive a context");
    Require(policyContext.SubjectId == subject && policyContext.TenantId == tenant &&
            policyContext.Permission == read && policyContext.Resource == policyResource,
        "the policy context must carry the frame identity and the request resource");
    Require(policyContext.RoleIds.Contains(maintainerRole),
        "the policy context must carry the frame role ids");
    Require(policyContext.ResourceSnapshot is PolicySnapshot { Queue: "team-a" },
        "the policy must receive the strong-typed snapshot from the attribute provider");
    Console.WriteLine("CRESTCREATES_AUTHORIZATION_POLICY_ALLOW_OK");

    // S5: one denying policy denies and is audited.
    var denyBaseline = decisionSink.Events.Count;
    var policyDenied = await service.AuthorizeAsync(new ResourceAuthorizationRequest(
        read, tenant, new ResourceRef(denyPolicyType, ResourceId.FromCanonical("d-1"))));
    Require(policyDenied.Code == ResourceAuthorizationDecisionCode.DeniedByPolicy,
        "a denying policy must produce DeniedByPolicy");
    Require(decisionSink.Events.Count == denyBaseline + 1 &&
            decisionSink.Events[^1].ResourceDecisionCode == ResourceAuthorizationDecisionCode.DeniedByPolicy,
        "a policy denial must be audited with its decision code");
    Console.WriteLine("CRESTCREATES_AUTHORIZATION_POLICY_DENY_OK");

    // S6: no policy registered for the requested permission means no allow path.
    queueCalls = queuePolicy.Calls;
    var missingPolicy = await service.AuthorizeAsync(new ResourceAuthorizationRequest(
        read, tenant, new ResourceRef(missingPolicyType, ResourceId.FromCanonical("m-1"))));
    Require(missingPolicy.Code == ResourceAuthorizationDecisionCode.DeniedByPolicy,
        "a permission without registered policies must deny");
    Require(queuePolicy.Calls == queueCalls,
        "policies registered for another permission must not run");
    Console.WriteLine("CRESTCREATES_AUTHORIZATION_POLICY_MISSING_OK");

    // S7: policy and attribute-provider failures fail closed as PolicyError.
    var errorBaseline = decisionSink.Events.Count;
    var policyError = await service.AuthorizeAsync(new ResourceAuthorizationRequest(
        read, tenant, new ResourceRef(errorPolicyType, ResourceId.FromCanonical("e-1"))));
    Require(policyError.Code == ResourceAuthorizationDecisionCode.PolicyError,
        "a throwing policy must fail closed with PolicyError");
    Require(decisionSink.Events.Count == errorBaseline + 1 &&
            decisionSink.Events[^1].ResourceDecisionCode == ResourceAuthorizationDecisionCode.PolicyError,
        "a policy failure must be audited as PolicyError");
    queueCalls = queuePolicy.Calls;
    var attributeError = await service.AuthorizeAsync(new ResourceAuthorizationRequest(
        read, tenant, new ResourceRef(attributeErrorType, ResourceId.FromCanonical("ae-1"))));
    Require(attributeError.Code == ResourceAuthorizationDecisionCode.PolicyError,
        "a failing attribute provider must fail closed with PolicyError");
    Require(queuePolicy.Calls == queueCalls,
        "no policy may run after the attribute provider failed");
    Console.WriteLine("CRESTCREATES_AUTHORIZATION_POLICY_ERROR_OK");

    // S8: deny priority — one deny beats an allow in the same permission evaluation.
    var mixedDenied = await service.AuthorizeAsync(new ResourceAuthorizationRequest(
        read, tenant, new ResourceRef(mixedPolicyType, ResourceId.FromCanonical("x-1"))));
    Require(mixedDenied.Code == ResourceAuthorizationDecisionCode.DeniedByPolicy,
        "a denying policy must beat an allowing policy");
    Console.WriteLine("CRESTCREATES_AUTHORIZATION_DENY_PRIORITY_OK");

    // S9: batch evaluation answers aligned and aggregates one audit event.
    var batchDeniedAcl = new ResourceRef(aclType, ResourceId.FromCanonical("a-2"));
    var batchBaseline = decisionSink.Events.Count;
    var batchResults = await service.AuthorizeManyAsync(new ResourceAuthorizationBatchRequest(
        read,
        tenant,
        new[]
        {
            new ResourceRef(tenantType, ResourceId.FromCanonical("t-2")),
            policyResource,
            batchDeniedAcl,
        }));
    Require(batchResults.Count == 3 &&
            batchResults[0].Code == ResourceAuthorizationDecisionCode.Allowed &&
            batchResults[1].Code == ResourceAuthorizationDecisionCode.Allowed &&
            batchResults[2].Code == ResourceAuthorizationDecisionCode.DeniedByAcl,
        "batch results must stay aligned with the requested resources");
    Require(decisionSink.Events.Count == batchBaseline + 1 &&
            decisionSink.Events[^1].Kind == PermissionDecisionKind.Denied &&
            decisionSink.Events[^1].ResourceType is null,
        "a batch with any denial must aggregate into one decision audit event");
    Console.WriteLine("CRESTCREATES_AUTHORIZATION_BATCH_OK");

    // S10: super-admin bypass is audited and short-circuits the data scope mode.
    frameAccessor.Frame = CreateFrame(tenant, subject, Array.Empty<RoleId>(), Array.Empty<PermissionName>(),
        isSuperAdmin: true);
    queueCalls = queuePolicy.Calls;
    var bypassBaseline = decisionSink.Events.Count;
    var bypass = await service.AuthorizeAsync(
        new ResourceAuthorizationRequest(read, tenant, policyResource));
    Require(bypass.Code == ResourceAuthorizationDecisionCode.SuperAdminBypass && bypass.IsAllowed,
        "a super admin must bypass the data scope mode");
    Require(queuePolicy.Calls == queueCalls, "bypass must not run policies");
    Require(decisionSink.Events.Count == bypassBaseline + 1 &&
            decisionSink.Events[^1].Kind == PermissionDecisionKind.SuperAdminBypass &&
            decisionSink.Events[^1].ResourceDecisionCode == ResourceAuthorizationDecisionCode.SuperAdminBypass,
        "a bypass must be audited with its decision code");
    Console.WriteLine("CRESTCREATES_AUTHORIZATION_SUPERADMIN_BYPASS_OK");

    // S11: the baseline fail-closed ladder, in its fixed decision priority.
    frameAccessor.Frame = null;
    var noFrame = await service.AuthorizeAsync(new ResourceAuthorizationRequest(
        read, tenant, new ResourceRef(tenantType, ResourceId.FromCanonical("t-3"))));
    Require(noFrame.Code == ResourceAuthorizationDecisionCode.DeniedNotAuthenticated,
        "a missing frame must deny as unauthenticated");
    frameAccessor.Frame = ExecutionFrame.CreateAnonymous(tenant);
    var anonymous = await service.AuthorizeAsync(new ResourceAuthorizationRequest(
        read, tenant, new ResourceRef(tenantType, ResourceId.FromCanonical("t-3"))));
    Require(anonymous.Code == ResourceAuthorizationDecisionCode.DeniedNotAuthenticated,
        "an anonymous frame must deny as unauthenticated");
    frameAccessor.Frame = frame;
    var unregistered = await service.AuthorizeAsync(new ResourceAuthorizationRequest(
        read, tenant, new ResourceRef(unknownType, ResourceId.FromCanonical("u-1"))));
    Require(unregistered.Code == ResourceAuthorizationDecisionCode.DeniedResourceTypeNotRegistered,
        "an unregistered resource type must deny");
    var tenantMismatch = await service.AuthorizeAsync(new ResourceAuthorizationRequest(
        read, otherTenant, new ResourceRef(tenantType, ResourceId.FromCanonical("t-3"))));
    Require(tenantMismatch.Code == ResourceAuthorizationDecisionCode.DeniedTenantMismatch,
        "a resource tenant mismatch must deny");
    frameAccessor.Frame = CreateFrame(tenant, subject, new[] { maintainerRole }, Array.Empty<PermissionName>());
    var noPermission = await service.AuthorizeAsync(new ResourceAuthorizationRequest(
        read, tenant, new ResourceRef(tenantType, ResourceId.FromCanonical("t-3"))));
    Require(noPermission.Code == ResourceAuthorizationDecisionCode.DeniedPermission,
        "a missing action permission must deny before the data scope mode");
    var ambientAccessor = new ExecutionFrameAccessor();
    ExecutionContext captured;
    using (ambientAccessor.Change(frame))
    {
        captured = ExecutionContext.Capture()!;
    }

    ExecutionContext.Run(captured, _ => Require(ambientAccessor.Frame is null,
        "captured request work must lose admission when the request scope ends"), null);
    Console.WriteLine("CRESTCREATES_AUTHORIZATION_BASELINE_FAIL_CLOSED_OK");

    Console.WriteLine("CRESTCREATES_AUTHORIZATION_NATIVE_OK");
    return 0;
}

static ExecutionFrame CreateFrame(
    TenantId tenant,
    SubjectId subject,
    IReadOnlyList<RoleId> roles,
    IReadOnlyList<PermissionName> permissions,
    bool isSuperAdmin = false,
    IReadOnlyList<ProviderRoleKey>? providerRoleKeys = null) => new(
        isAuthenticated: true,
        isSuperAdmin: isSuperAdmin,
        subjectId: subject,
        tenantId: tenant,
        subjectTenantId: tenant,
        authenticationProvider: providerRoleKeys is null ? null : "portal",
        roleNames: Array.Empty<string>(),
        roleIds: roles,
        providerRoleKeys: providerRoleKeys,
        permissions: permissions);

static void Require(bool condition, string message)
{
    if (!condition)
    {
        throw new InvalidOperationException(message);
    }
}
