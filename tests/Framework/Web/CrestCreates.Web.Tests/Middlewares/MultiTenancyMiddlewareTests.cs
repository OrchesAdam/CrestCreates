using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Claims;
using System.Threading.Tasks;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.MultiTenancy;
using CrestCreates.MultiTenancy.Abstract;
using CrestCreates.MultiTenancy.Middleware;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CrestCreates.Web.Tests.Middlewares;

public class MultiTenancyMiddlewareTests
{
    [Fact]
    public async Task InvokeAsync_WithUnavailableTenant_ReturnsForbidden()
    {
        var services = new ServiceCollection();
        services.AddSingleton<ITenantProvider>(new NullTenantProvider());
        var serviceProvider = services.BuildServiceProvider();
        var currentTenant = new CurrentTenant(serviceProvider);
        var middleware = new MultiTenancyMiddleware(
            _ => Task.CompletedTask,
            NullLogger<MultiTenancyMiddleware>.Instance);
        var context = new DefaultHttpContext
        {
            RequestServices = serviceProvider,
            TraceIdentifier = "trace-tenant-unavailable"
        };
        context.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(context, currentTenant, new StaticTenantResolver("tenant-a"));

        context.Response.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
    }

    [Fact]
    public async Task InvokeAsync_WithValidTenant_SetsCurrentTenantAndCallsNext()
    {
        var services = new ServiceCollection();
        services.AddSingleton<ITenantProvider>(new DelayedTenantProvider("tenant-a"));
        var serviceProvider = services.BuildServiceProvider();
        var currentTenant = new CurrentTenant(serviceProvider);
        var nextCalled = false;
        var middleware = new MultiTenancyMiddleware(
            _ =>
            {
                nextCalled = true;
                currentTenant.Id.Should().Be("tenant-a");
                return Task.CompletedTask;
            },
            NullLogger<MultiTenancyMiddleware>.Instance);
        var context = new DefaultHttpContext
        {
            RequestServices = serviceProvider
        };

        await middleware.InvokeAsync(context, currentTenant, new StaticTenantResolver("tenant-a"));

        nextCalled.Should().BeTrue();
    }

    [Fact]
    public async Task InvokeAsync_WithUnknownTenant_ReturnsForbiddenInsteadOfFallingBackToHost()
    {
        var middleware = new MultiTenancyMiddleware(
            _ => throw new InvalidOperationException("an unknown tenant must not reach the next middleware"),
            NullLogger<MultiTenancyMiddleware>.Instance);
        var context = new DefaultHttpContext { TraceIdentifier = "trace-tenant-unknown" };
        context.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(context, new FakeCurrentTenant(null!), new NotFoundTenantResolver());

        context.Response.StatusCode.Should().Be(StatusCodes.Status403Forbidden,
            "an explicitly supplied but unknown tenant must never silently use the host database");
    }

    [Fact]
    public async Task CompositeResolver_PreservesTerminalResolutionError()
    {
        var resolver = new CompositeTenantResolver(
            new ITenantResolver[] { new NotFoundTenantResolver(), new NotResolvedTenantResolver() },
            NullLogger<CompositeTenantResolver>.Instance);

        var result = await resolver.ResolveAsync(new DefaultHttpContext());

        result.IsResolved.Should().BeFalse();
        result.Error!.Code.Should().Be("TENANT_NOT_FOUND",
            "a resolver that observed an identifier and failed is terminal; falling through would run in the host tenant");
    }

    [Fact]
    public async Task InvokeAsync_WithSkipMetadata_SkipsTenantResolution()
    {
        var nextCalled = false;
        var middleware = new MultiTenancyMiddleware(
            _ =>
            {
                nextCalled = true;
                return Task.CompletedTask;
            },
            NullLogger<MultiTenancyMiddleware>.Instance);
        var currentTenant = new FakeCurrentTenant("tenant-a");
        var context = new DefaultHttpContext
        {
            TraceIdentifier = "trace-skip-tenant-resolution"
        };
        context.Response.Body = new MemoryStream();
        context.SetEndpoint(new Endpoint(
            _ => Task.CompletedTask,
            new EndpointMetadataCollection(new SkipTenantResolutionMetadata()),
            "health"));

        await middleware.InvokeAsync(context, currentTenant, new ThrowingTenantResolver());

        nextCalled.Should().BeTrue();
        context.Response.StatusCode.Should().Be(StatusCodes.Status200OK);
    }

    [Fact]
    public async Task InvokeAsync_WithTenantMismatchAfterAuthentication_ReturnsForbidden()
    {
        var middleware = new TenantBoundaryMiddleware(
            _ => Task.CompletedTask,
            NullLogger<TenantBoundaryMiddleware>.Instance);
        var currentTenant = new FakeCurrentTenant("tenant-a");
        var currentUser = new FakeCurrentUser("tenant-b", isAuthenticated: true, isSuperAdmin: false);
        var context = new DefaultHttpContext
        {
            TraceIdentifier = "trace-tenant-boundary"
        };
        context.Response.Body = new MemoryStream();
        context.User = new ClaimsPrincipal(new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.NameIdentifier, "user-1")
        }, "Test"));

        await middleware.InvokeAsync(context, currentTenant, currentUser);

        context.Response.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task Tenant_bound_user_in_blank_context_requires_explicit_endpoint_opt_in(
        bool? allowWithoutContext, bool shouldProceed)
    {
        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();
        if (allowWithoutContext is bool allow)
        {
            context.SetEndpoint(new Endpoint(
                _ => Task.CompletedTask,
                new EndpointMetadataCollection(new SkipTenantResolutionMetadata(allow)),
                "test endpoint"));
        }

        var nextCalled = false;
        var middleware = new TenantBoundaryMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        }, NullLogger<TenantBoundaryMiddleware>.Instance);

        await middleware.InvokeAsync(context, new FakeCurrentTenant(string.Empty),
            new FakeCurrentUser("tenant-a", isAuthenticated: true, isSuperAdmin: false));

        nextCalled.Should().Be(shouldProceed);
        context.Response.StatusCode.Should().Be(shouldProceed ? StatusCodes.Status200OK : StatusCodes.Status403Forbidden);
    }

    private sealed class StaticTenantResolver : ITenantResolver
    {
        private readonly string _tenantId;

        public StaticTenantResolver(string tenantId)
        {
            _tenantId = tenantId;
        }


        public async Task<TenantResolutionResult> ResolveAsync(HttpContext httpContext)
        {
            return TenantResolutionResult.Success(
                _tenantId,
                "tenantId",
                null,
                "StaticTenantResolver");
        }
    }

    private sealed class StaticTenantProvider : ITenantProvider
    {
        private readonly string _tenantId;

        public StaticTenantProvider(string tenantId)
        {
            _tenantId = tenantId;
        }

        public Task<ITenantInfo?> GetTenantAsync(string tenantId, System.Threading.CancellationToken cancellationToken = default)
        {
            return Task.FromResult<ITenantInfo?>(new TenantInfo(_tenantId, _tenantId));
        }
    }

    private sealed class DelayedTenantProvider : ITenantProvider
    {
        private readonly string _tenantId;

        public DelayedTenantProvider(string tenantId)
        {
            _tenantId = tenantId;
        }

        public async Task<ITenantInfo?> GetTenantAsync(string tenantId, System.Threading.CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            return new TenantInfo(_tenantId, _tenantId);
        }
    }

    private sealed class NullTenantProvider : ITenantProvider
    {
        public Task<ITenantInfo?> GetTenantAsync(string tenantId, System.Threading.CancellationToken cancellationToken = default)
        {
            return Task.FromResult<ITenantInfo?>(null!);
        }
    }

    private sealed class ThrowingTenantResolver : ITenantResolver
    {
        public Task<TenantResolutionResult> ResolveAsync(HttpContext httpContext)
        {
            throw new InvalidOperationException("Tenant resolution should have been skipped.");
        }
    }

    private sealed class NotFoundTenantResolver : ITenantResolver
    {
        public Task<TenantResolutionResult> ResolveAsync(HttpContext httpContext)
            => Task.FromResult(TenantResolutionResult.NotFound("Test"));
    }

    private sealed class NotResolvedTenantResolver : ITenantResolver
    {
        public Task<TenantResolutionResult> ResolveAsync(HttpContext httpContext)
            => Task.FromResult(TenantResolutionResult.NotResolved("Test"));
    }

    private sealed class FakeCurrentTenant : ICurrentTenant
    {
        public FakeCurrentTenant(string tenantId)
        {
            Id = tenantId;
            Tenant = new TenantInfo(tenantId, tenantId);
        }

        public ITenantInfo Tenant { get; }
        public string Id { get; }
        public Task<IDisposable> ChangeAsync(string tenantId) => throw new NotSupportedException();
        public IDisposable Change(ITenantInfo? tenant)
        {
            throw new NotImplementedException();
        }

        public void SetTenantId(string tenantId) => throw new NotSupportedException();
    }

    private sealed class FakeCurrentUser : ICurrentUser
    {
        public FakeCurrentUser(string tenantId, bool isAuthenticated, bool isSuperAdmin)
        {
            TenantId = tenantId;
            IsAuthenticated = isAuthenticated;
            IsSuperAdmin = isSuperAdmin;
        }

        public string Id => "user-1";
        public string UserName => "tester";
        public bool IsAuthenticated { get; }
        public string TenantId { get; }
        public string[] Roles => Array.Empty<string>();
        public Guid? OrganizationId => null;
        public IReadOnlyList<Guid> OrganizationIds => Array.Empty<Guid>();
        public int DataScopeValue => 0;
        public bool IsSuperAdmin { get; }
        public string FindClaimValue(string claimType) => string.Empty;
        public string[] FindClaimValues(string claimType) => Array.Empty<string>();
        public bool IsInRole(string roleName) => false;
        public bool IsInOrganization(Guid orgId) => false;
    }
}
