using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.Core.Abstractions.Identity;
using CrestCreates.Domain.Shared.Permissions;
using CrestCreates.MultiTenancy.Abstract;
using CrestCreates.AspNetCore.Authorization;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CrestCreates.Web.Tests.Middlewares;

public class ExecutionFrameMiddlewareTests
{
    [Fact]
    public async Task InvokeAsync_WhenResolutionSucceeds_ResolvesOnceAndPublishesFrameDownstream()
    {
        var frame = ExecutionFrame.CreateAnonymous(new TenantId("tenant-a"));
        var resolver = new StubFrameResolver(ExecutionFrameResolution.Success(frame));
        var accessor = new CrestCreates.Authorization.ExecutionFrameAccessor();
        ExecutionFrame? observed = null;
        var middleware = CreateMiddleware(_ =>
        {
            observed = accessor.Frame;
            return Task.CompletedTask;
        });
        var context = CreateContext();

        await middleware.InvokeAsync(context, resolver, accessor);

        resolver.Calls.Should().Be(1, "admission is resolved exactly once per request");
        observed.Should().BeSameAs(frame);
        accessor.Frame.Should().BeNull("the frame is scoped to the request invocation");
        context.Response.StatusCode.Should().Be(StatusCodes.Status200OK);
    }

    [Fact]
    public async Task InvokeAsync_WhenFrameWasPreviouslySet_RestoresItAfterTheRequest()
    {
        var previous = ExecutionFrame.CreateAnonymous(tenantId: null);
        var resolved = ExecutionFrame.CreateAnonymous(new TenantId("tenant-a"));
        var resolver = new StubFrameResolver(ExecutionFrameResolution.Success(resolved));
        var accessor = new CrestCreates.Authorization.ExecutionFrameAccessor();
        var middleware = CreateMiddleware(_ => Task.CompletedTask);
        var context = CreateContext();

        using (accessor.Change(previous))
        {
            await middleware.InvokeAsync(context, resolver, accessor);

            accessor.Frame.Should().BeSameAs(previous);
        }
    }

    [Fact]
    public async Task InvokeAsync_ForTenantAgnosticEndpoint_PassesTheEndpointOptInToTheResolver()
    {
        var resolver = new StubFrameResolver(
            ExecutionFrameResolution.Success(ExecutionFrame.CreateAnonymous(tenantId: null)));
        var accessor = new CrestCreates.Authorization.ExecutionFrameAccessor();
        var middleware = CreateMiddleware(_ => Task.CompletedTask);
        var context = CreateContext();
        context.SetEndpoint(new Endpoint(
            _ => Task.CompletedTask,
            new EndpointMetadataCollection(new SkipTenantResolutionMetadata(allowTenantPrincipalWithoutContext: true)),
            "health"));

        await middleware.InvokeAsync(context, resolver, accessor);

        resolver.LastContext.Should().Be(new ExecutionFrameResolutionContext(
            IsTenantAgnosticEndpoint: true,
            AllowTenantPrincipalWithoutContext: true));
    }

    [Fact]
    public async Task InvokeAsync_WithoutEndpointMetadata_DefaultsToTenantBoundEndpoint()
    {
        var resolver = new StubFrameResolver(
            ExecutionFrameResolution.Success(ExecutionFrame.CreateAnonymous(tenantId: null)));
        var accessor = new CrestCreates.Authorization.ExecutionFrameAccessor();
        var middleware = CreateMiddleware(_ => Task.CompletedTask);
        var context = CreateContext();

        await middleware.InvokeAsync(context, resolver, accessor);

        resolver.LastContext.Should().Be(ExecutionFrameResolutionContext.Default);
    }

    [Fact]
    public async Task InvokeAsync_WhenIdentityIsNotActive_ReturnsUnauthorizedAndStopsTheRequest()
    {
        var resolver = new StubFrameResolver(
            ExecutionFrameResolution.Rejected(ExecutionFrameRejection.IdentityNotActive));
        var accessor = new CrestCreates.Authorization.ExecutionFrameAccessor();
        var nextCalled = false;
        var middleware = CreateMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });
        var context = CreateContext("trace-identity");

        await middleware.InvokeAsync(context, resolver, accessor);

        nextCalled.Should().BeFalse("a rejected admission must not reach downstream handlers");
        accessor.Frame.Should().BeNull();
        context.Response.StatusCode.Should().Be(StatusCodes.Status401Unauthorized);
        using var body = JsonDocument.Parse(ReadResponseBody(context));
        body.RootElement.GetProperty("Code").GetInt32().Should().Be(StatusCodes.Status401Unauthorized);
        body.RootElement.GetProperty("TraceId").GetString().Should().Be("trace-identity");
    }

    [Fact]
    public async Task InvokeAsync_WhenTenantBoundaryIsViolated_ReturnsForbiddenAndStopsTheRequest()
    {
        var resolver = new StubFrameResolver(
            ExecutionFrameResolution.Rejected(ExecutionFrameRejection.TenantBoundaryViolation));
        var accessor = new CrestCreates.Authorization.ExecutionFrameAccessor();
        var nextCalled = false;
        var middleware = CreateMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });
        var context = CreateContext("trace-boundary");

        await middleware.InvokeAsync(context, resolver, accessor);

        nextCalled.Should().BeFalse("a rejected admission must not reach downstream handlers");
        accessor.Frame.Should().BeNull();
        context.Response.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
        using var body = JsonDocument.Parse(ReadResponseBody(context));
        body.RootElement.GetProperty("Code").GetInt32().Should().Be(StatusCodes.Status403Forbidden);
        body.RootElement.GetProperty("Message").GetString().Should().Be("当前用户无权访问该租户上下文");
    }

    private static ExecutionFrameMiddleware CreateMiddleware(RequestDelegate next)
        => new(next, NullLogger<ExecutionFrameMiddleware>.Instance);

    private static DefaultHttpContext CreateContext(string traceIdentifier = "trace-frame")
    {
        var context = new DefaultHttpContext { TraceIdentifier = traceIdentifier };
        context.Response.Body = new MemoryStream();
        return context;
    }

    private static string ReadResponseBody(HttpContext context)
    {
        context.Response.Body.Position = 0;
        using var reader = new StreamReader(context.Response.Body);
        return reader.ReadToEnd();
    }

    private sealed class StubFrameResolver : IExecutionFrameResolver
    {
        private readonly ExecutionFrameResolution _resolution;

        public StubFrameResolver(ExecutionFrameResolution resolution)
        {
            _resolution = resolution;
        }

        public int Calls { get; private set; }

        public ExecutionFrameResolutionContext? LastContext { get; private set; }

        public Task<ExecutionFrameResolution> ResolveAsync(
            ExecutionFrameResolutionContext context,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            LastContext = context;
            return Task.FromResult(_resolution);
        }
    }
}
