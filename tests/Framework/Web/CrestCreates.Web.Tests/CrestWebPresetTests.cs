using System.Threading;
using CrestCreates.ModuleDiagnostics.Modules;
using CrestCreates.ModuleDiagnostics.Stores;
using CrestCreates.MultiTenancy.Abstract;
using CrestCreates.AuditLogging.Middlewares;
using CrestCreates.Accountability.Bootstrap;
using CrestCreates.Accountability.InMemory;
using CrestCreates.Accountability.Recording;
using CrestCreates.Accountability.Abstractions.Sinks;
using CrestCreates.Web;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace CrestCreates.Web.Tests;

[Collection("Dynamic API generated registry")]
public class CrestWebPresetTests
{
    [Fact]
    public void AddCrestWeb_ShouldAcceptOptionsDelegate()
    {
        var builder = WebApplication.CreateBuilder();

        builder.AddCrestWeb(options => options.UseOpenIddict(false));

        builder.Services.Should().NotBeEmpty();
    }

    [Fact]
    public void AddCrestWeb_ShouldRegisterAccountabilityHttpMainline()
    {
        var builder = WebApplication.CreateBuilder();

        builder.AddCrestWeb(options => options.UseOpenIddict(false));

        builder.Services.Should().ContainSingle(descriptor =>
            descriptor.ServiceType == typeof(AccountabilityHttpTerminalObserverMiddleware));
        builder.Services.Should().Contain(descriptor =>
            descriptor.ServiceType == typeof(AccountabilityHttpOperationScopeMiddleware));
    }

    [Fact]
    public void ProductionHostCanRequireSinkAfterAddCrestWeb()
    {
        var builder = WebApplication.CreateBuilder();
        builder.AddCrestWeb(options => options.UseOpenIddict(false));

        builder.Services.AddAccountability(options => options.RequireAtLeastOneSink = true);
        using var provider = builder.Services.BuildServiceProvider();

        provider.GetRequiredService<AccountabilityOptions>()
            .RequireAtLeastOneSink.Should().BeTrue();
    }

    [Fact]
    public void CrestWebAccountabilityConfigurationIsNotFirstCallWins()
    {
        var builder = WebApplication.CreateBuilder();
        builder.AddCrestWeb(options => options.UseOpenIddict(false));
        builder.Services.AddAccountability(options => options.RequireAtLeastOneSink = true);
        builder.Services.AddAccountability(options => options.RequireAtLeastOneSink = false);
        using var provider = builder.Services.BuildServiceProvider();

        provider.GetRequiredService<AccountabilityOptions>()
            .RequireAtLeastOneSink.Should().BeFalse();
    }

    [Fact]
    public async Task ProductionHostWithoutRequiredSinkFailsStartup()
    {
        var builder = WebApplication.CreateBuilder();
        builder.AddCrestWeb(options => options.UseOpenIddict(false));
        builder.Services.AddAccountability(options => options.RequireAtLeastOneSink = true);
        using var provider = builder.Services.BuildServiceProvider();
        var validator = provider.GetServices<IHostedService>()
            .Single(service => service.GetType().Name == "AccountabilityCompositionValidator");

        await validator.Invoking(service => service.StartAsync(CancellationToken.None))
            .Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*ACCOUNTABILITY_SINK_REQUIRED*");
    }

    [Fact]
    public async Task DevelopmentHostExplicitlyRegistersInMemorySink()
    {
        var builder = WebApplication.CreateBuilder();
        builder.AddCrestWeb(options => options.UseOpenIddict(false));
        builder.Services.AddAccountability(options => options.RequireAtLeastOneSink = true);
        builder.Services.AddSingleton<IAuditSink>(new InMemoryAuditSink());
        using var provider = builder.Services.BuildServiceProvider();
        var validator = provider.GetServices<IHostedService>()
            .Single(service => service.GetType().Name == "AccountabilityCompositionValidator");

        await validator.Invoking(service => service.StartAsync(CancellationToken.None))
            .Should().NotThrowAsync();
    }

    [Fact]
    public void MapCrestWeb_ShouldNotMapOpenIddictEndpoints_WhenDisabled()
    {

        var builder = WebApplication.CreateBuilder();
        builder.AddCrestWeb(options => options.UseOpenIddict(false));

        var app = builder.Build();

        app.MapCrestWeb();

        var routeEndpoints = ((IEndpointRouteBuilder)app).DataSources
            .SelectMany(dataSource => dataSource.Endpoints)
            .OfType<RouteEndpoint>()
            .Select(endpoint => endpoint.RoutePattern.RawText)
            .Where(route => !string.IsNullOrWhiteSpace(route))
            .ToArray();

        routeEndpoints.Should().NotContain("/connect/authorize");
        routeEndpoints.Should().NotContain("/connect/token");
        routeEndpoints.Should().NotContain("/connect/userinfo");
        routeEndpoints.Should().NotContain("/connect/logout");
    }

    [Fact]
    public void MapCrestWeb_ShouldMapHealthEndpoint()
    {

        var builder = WebApplication.CreateBuilder();
        builder.AddCrestWeb(options => options.UseOpenIddict(false));

        var app = builder.Build();

        app.MapCrestWeb();

        var routeEndpoints = ((IEndpointRouteBuilder)app).DataSources
            .SelectMany(dataSource => dataSource.Endpoints)
            .OfType<RouteEndpoint>()
            .Where(endpoint => !string.IsNullOrWhiteSpace(endpoint.RoutePattern.RawText))
            .ToArray();

        routeEndpoints.Select(endpoint => endpoint.RoutePattern.RawText).Should().Contain("/health");
        routeEndpoints.Single(endpoint => endpoint.RoutePattern.RawText == "/health")
            .Metadata
            .GetMetadata<SkipTenantResolutionMetadata>()!
            .AllowTenantPrincipalWithoutContext.Should().BeTrue();
    }

    [Fact]
    public void AddCrestWeb_ShouldRegisterModuleDiagnostics()
    {

        var builder = WebApplication.CreateBuilder();
        builder.AddCrestWeb(options => options.UseOpenIddict(false));

        using var serviceProvider = builder.Services.BuildServiceProvider();

        serviceProvider.GetRequiredService<IModuleDiagnosticsStore>().Should().NotBeNull();
        using var anotherProvider = builder.Services.BuildServiceProvider();
        serviceProvider.GetRequiredService<IModuleDiagnosticsStore>().Should()
            .NotBeSameAs(anotherProvider.GetRequiredService<IModuleDiagnosticsStore>());

        var registrations = serviceProvider
            .GetRequiredService<IOptions<HealthCheckServiceOptions>>()
            .Value
            .Registrations;

        registrations.Select(registration => registration.Name).Should().Contain("modules");
    }

    [Fact]
    public void InitializeCrestAsync_ShouldBeExposedOnWebApplication()
    {
        var method = typeof(CrestCreatesWebApplicationExtensions)
            .GetMethods()
            .SingleOrDefault(method => method.Name == "InitializeCrestAsync");

        method.Should().NotBeNull();
    }
}
