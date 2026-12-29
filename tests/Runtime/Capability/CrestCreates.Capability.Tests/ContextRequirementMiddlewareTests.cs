using System.Security.Claims;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.Capability.Abstractions;
using CrestCreates.Capability.Middleware;
using CrestCreates.Metadata.Abstractions.DescriptorCapability;
using CrestCreates.MultiTenancy.Abstract;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Moq;
using Xunit;

namespace CrestCreates.Capability.Tests;

public class ContextRequirementMiddlewareTests
{
    private static IOptions<CapabilityPipelineOptions> AmbientFallback()
        => Options.Create(new CapabilityPipelineOptions
        {
            AllowAmbientContextWithoutExecutionFrame = true
        });

    private static CapabilityExecutionContext CreateContext(
        CapabilityContextRequirement contextRequirement = CapabilityContextRequirement.Host,
        CapabilityIdentityRequirement identityRequirement = CapabilityIdentityRequirement.None)
        => new()
        {
            ServiceProvider = null!,
            CapabilityName = "test.context",
            CapabilityVersion = 1,
            CapabilityContractHash = "abc",
            ContextRequirement = contextRequirement,
            IdentityRequirement = identityRequirement
        };

    private static Mock<ICurrentTenant> CreateTenant(string? tenantId)
    {
        var mock = new Mock<ICurrentTenant>();
        mock.SetupGet(tenant => tenant.Id).Returns(tenantId);
        return mock;
    }

    private static Mock<ICurrentUser> CreateUser(bool isAuthenticated)
    {
        var mock = new Mock<ICurrentUser>();
        mock.SetupGet(user => user.IsAuthenticated).Returns(isAuthenticated);
        return mock;
    }

    [Fact]
    public async Task TenantRequired_BlankTenant_FailsClosed_BeforeAuthorization()
    {
        var authService = new Mock<ICapabilityAuthorizationService>();
        var middleware = new ContextRequirementMiddleware(
            CreateTenant(null).Object, CreateUser(true).Object, options: AmbientFallback());
        var authorization = new AuthorizationMiddleware(authService.Object);
        var context = CreateContext(CapabilityContextRequirement.Tenant, CapabilityIdentityRequirement.Authenticated);
        var terminalReached = false;

        var result = await middleware.InvokeAsync(context, innerContext =>
            authorization.InvokeAsync(innerContext, _ =>
            {
                terminalReached = true;
                return Task.FromResult(CapabilityExecutionResult.Success("ok", TimeSpan.Zero));
            }));

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be("CAPABILITY_CONTEXT_REQUIRED");
        terminalReached.Should().BeFalse();
        authService.Verify(
            service => service.AuthorizeAsync(
                It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<IReadOnlyList<string>>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task TenantRequired_WhitespaceTenant_FailsClosed()
    {
        var middleware = new ContextRequirementMiddleware(
            CreateTenant("   ").Object, CreateUser(true).Object, options: AmbientFallback());
        var context = CreateContext(CapabilityContextRequirement.Tenant);

        var result = await middleware.InvokeAsync(context, _ =>
            Task.FromResult(CapabilityExecutionResult.Success("ok", TimeSpan.Zero)));

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be("CAPABILITY_CONTEXT_REQUIRED");
    }

    [Fact]
    public async Task TenantRequired_ResolvedTenant_SetsTenantIdAndProceeds()
    {
        var middleware = new ContextRequirementMiddleware(
            CreateTenant("tenant-1").Object, CreateUser(true).Object, options: AmbientFallback());
        var context = CreateContext(CapabilityContextRequirement.Tenant, CapabilityIdentityRequirement.Authenticated);

        var result = await middleware.InvokeAsync(context, _ =>
            Task.FromResult(CapabilityExecutionResult.Success("ok", TimeSpan.Zero)));

        result.IsSuccess.Should().BeTrue();
        context.TenantId.Should().Be("tenant-1");
    }

    [Fact]
    public async Task TenantRequired_AcceptsResolvedNonHttpHostTenant()
    {
        var hostTenantContext = new Mock<ITenantContext>();
        hostTenantContext.SetupGet(tenant => tenant.CurrentTenantId).Returns("tenant-1");
        var middleware = new ContextRequirementMiddleware(
            tenantContext: hostTenantContext.Object, options: AmbientFallback());
        var context = CreateContext(CapabilityContextRequirement.Tenant);

        var result = await middleware.InvokeAsync(context, _ =>
            Task.FromResult(CapabilityExecutionResult.Success("ok", TimeSpan.Zero)));

        result.IsSuccess.Should().BeTrue();
        context.TenantId.Should().Be("tenant-1");
    }

    [Fact]
    public async Task TenantRequired_DoesNotReplaceBlankAuthoritativeTenantWithAnInvocationTenant()
    {
        var hostTenantContext = new Mock<ITenantContext>();
        hostTenantContext.SetupGet(tenant => tenant.CurrentTenantId).Returns("invocation-tenant");
        var middleware = new ContextRequirementMiddleware(
            CreateTenant(null).Object, tenantContext: hostTenantContext.Object, options: AmbientFallback());
        var context = CreateContext(CapabilityContextRequirement.Tenant);
        context.TenantId = "invocation-tenant";

        var result = await middleware.InvokeAsync(context, _ =>
            Task.FromResult(CapabilityExecutionResult.Success("ok", TimeSpan.Zero)));

        result.ErrorCode.Should().Be("CAPABILITY_CONTEXT_REQUIRED");
    }

    [Fact]
    public void Default_pipeline_checks_context_between_tenant_resolution_and_authorization()
    {
        using var services = new ServiceCollection().AddCapabilityPipeline().BuildServiceProvider();
        var middleware = services.GetRequiredService<CapabilityPipelineBuilder>().MiddlewareTypes;

        middleware.Should().ContainInOrder(typeof(TenantMiddleware), typeof(ContextRequirementMiddleware),
            typeof(AuthorizationMiddleware));
    }

    [Fact]
    public async Task TenantRequired_UnauthenticatedIdentity_ReturnsUnauthorized()
    {
        var middleware = new ContextRequirementMiddleware(
            CreateTenant("tenant-1").Object, CreateUser(false).Object, options: AmbientFallback());
        var context = CreateContext(CapabilityContextRequirement.Tenant, CapabilityIdentityRequirement.Authenticated);
        var terminalReached = false;

        var result = await middleware.InvokeAsync(context, _ =>
        {
            terminalReached = true;
            return Task.FromResult(CapabilityExecutionResult.Success("ok", TimeSpan.Zero));
        });

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be("UNAUTHORIZED");
        terminalReached.Should().BeFalse();
    }

    [Fact]
    public async Task TenantRequired_AuthenticatedPrincipal_SatisfiesIdentityRequirement()
    {
        var middleware = new ContextRequirementMiddleware(
            CreateTenant("tenant-1").Object, null, options: AmbientFallback());
        var context = CreateContext(CapabilityContextRequirement.Tenant, CapabilityIdentityRequirement.Authenticated);
        context.Principal = new ClaimsPrincipal(new ClaimsIdentity("Test"));

        var result = await middleware.InvokeAsync(context, _ =>
            Task.FromResult(CapabilityExecutionResult.Success("ok", TimeSpan.Zero)));

        result.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task TenantRequired_WithoutFrame_DefaultFailsClosedEvenWithAmbientTenant()
    {
        var middleware = new ContextRequirementMiddleware(
            CreateTenant("tenant-1").Object, CreateUser(true).Object, frameAccessor: new NullFrameAccessor());
        var context = CreateContext(CapabilityContextRequirement.Tenant);

        var result = await middleware.InvokeAsync(context, _ =>
            Task.FromResult(CapabilityExecutionResult.Success("ok", TimeSpan.Zero)));

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be("CAPABILITY_CONTEXT_REQUIRED",
            "ambient context must not stand in for a missing execution frame by default");
    }

    [Fact]
    public async Task AuthenticatedRequired_WithoutFrame_DefaultFailsClosedEvenWithAmbientUser()
    {
        var middleware = new ContextRequirementMiddleware(
            CreateTenant("tenant-1").Object, CreateUser(true).Object, frameAccessor: new NullFrameAccessor());
        var context = CreateContext(CapabilityContextRequirement.Tenant, CapabilityIdentityRequirement.Authenticated);

        var result = await middleware.InvokeAsync(context, _ =>
            Task.FromResult(CapabilityExecutionResult.Success("ok", TimeSpan.Zero)));

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be("CAPABILITY_CONTEXT_REQUIRED");
    }

    [Fact]
    public async Task ExecutionFrame_IsAuthoritativeOverAmbientContext()
    {
        var frameAccessor = new FixedFrameAccessor(ExecutionFrame.Anonymous);
        var middleware = new ContextRequirementMiddleware(
            CreateTenant("ambient-tenant").Object, CreateUser(true).Object, frameAccessor: frameAccessor,
            options: AmbientFallback());
        var context = CreateContext(CapabilityContextRequirement.Tenant, CapabilityIdentityRequirement.Authenticated);

        var result = await middleware.InvokeAsync(context, _ =>
            Task.FromResult(CapabilityExecutionResult.Success("ok", TimeSpan.Zero)));

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be("CAPABILITY_CONTEXT_REQUIRED");
    }

    [Fact]
    public async Task HostRequirement_BlankTenant_PassesThrough()
    {
        var middleware = new ContextRequirementMiddleware(null, null);
        var context = CreateContext();

        var result = await middleware.InvokeAsync(context, _ =>
            Task.FromResult(CapabilityExecutionResult.Success("ok", TimeSpan.Zero)));

        result.IsSuccess.Should().BeTrue();
        context.TenantId.Should().BeNull();
    }

    [Fact]
    public async Task AnonymousRequirement_WithoutIdentity_PassesThrough()
    {
        var middleware = new ContextRequirementMiddleware(null, CreateUser(false).Object);
        var context = CreateContext(CapabilityContextRequirement.Anonymous);

        var result = await middleware.InvokeAsync(context, _ =>
            Task.FromResult(CapabilityExecutionResult.Success("ok", TimeSpan.Zero)));

        result.IsSuccess.Should().BeTrue();
    }

    private sealed class NullFrameAccessor : IExecutionFrameAccessor
    {
        public ExecutionFrame? Frame => null;

        public IDisposable Change(ExecutionFrame? frame) => throw new NotSupportedException();
    }

    private sealed class FixedFrameAccessor(ExecutionFrame frame) : IExecutionFrameAccessor
    {
        public ExecutionFrame? Frame => frame;

        public IDisposable Change(ExecutionFrame? updated) => throw new NotSupportedException();
    }
}