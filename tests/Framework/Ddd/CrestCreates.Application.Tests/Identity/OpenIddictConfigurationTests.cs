using System;
using CrestCreates.AspNetCore.Authentication.OpenIddict;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Moq;
using Xunit;

namespace CrestCreates.Application.Tests.Identity;

public class OpenIddictConfigurationTests
{
    [Fact]
    public void Server_preflight_rejects_an_invalid_issuer_before_host_initialization()
    {
        var services = new ServiceCollection();
        var environment = new Mock<IHostEnvironment>();
        environment.SetupGet(value => value.EnvironmentName).Returns(Environments.Development);
        services.AddSingleton(environment.Object);
        services.AddOpenIddictServer(options =>
        {
            options.Issuer = "not-an-absolute-uri";
            options.EnableDevelopmentEphemeralKeys = true;
        });
        using var provider = services.BuildServiceProvider();

        var action = () => provider.ValidateOpenIddictServerConfiguration();

        action.Should().Throw<InvalidOperationException>().WithMessage("*Issuer*");
    }
}
