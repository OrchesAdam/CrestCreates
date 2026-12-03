using System;
using System.Collections.Generic;
using CrestCreates.Infrastructure.Authorization;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace CrestCreates.Infrastructure.Tests.Identity;

public class IdentityAuthenticationServiceCollectionExtensionsTests
{
    [Fact]
    public void Options_use_the_final_configuration_service()
    {
        var initialConfiguration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Identity:MinPasswordLength"] = "10",
            })
            .Build();
        var finalConfiguration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Identity:MinPasswordLength"] = "14",
            })
            .Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(finalConfiguration);

        services.AddCrestIdentityAuthentication(initialConfiguration);
        using var provider = services.BuildServiceProvider();

        provider.GetRequiredService<IOptions<IdentityAuthenticationOptions>>().Value.MinPasswordLength
            .Should().Be(14);
    }

    [Theory]
    [InlineData("RequireDigit")]
    [InlineData("RequireLowercase")]
    [InlineData("RequireUppercase")]
    [InlineData("RequireNonAlphanumeric")]
    public void Identity_options_reject_explicit_whitespace_boolean_with_configuration_key(string key)
    {
        foreach (var value in new[] { "", " ", "\t\r\n" })
        {
            var services = new ServiceCollection();
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { [$"Identity:{key}"] = value })
                .Build();

            services.AddCrestIdentityAuthentication(configuration);
            using var provider = services.BuildServiceProvider();
            var action = () => provider.GetRequiredService<IOptions<IdentityAuthenticationOptions>>().Value;

            action.Should().Throw<InvalidOperationException>()
                .WithMessage($"*Configuration key 'Identity:{key}' contains an invalid value.*");
        }
    }

    [Theory]
    [InlineData("MinPasswordLength")]
    [InlineData("MaxAccessFailedCount")]
    [InlineData("LockoutMinutes")]
    public void Identity_options_reject_explicit_whitespace_integer_with_configuration_key(string key)
    {
        foreach (var value in new[] { "", " ", "\t\r\n" })
        {
            var services = new ServiceCollection();
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { [$"Identity:{key}"] = value })
                .Build();

            services.AddCrestIdentityAuthentication(configuration);
            using var provider = services.BuildServiceProvider();
            var action = () => provider.GetRequiredService<IOptions<IdentityAuthenticationOptions>>().Value;

            action.Should().Throw<InvalidOperationException>()
                .WithMessage($"*Configuration key 'Identity:{key}' contains an invalid value.*");
        }
    }

    [Fact]
    public void Registration_uses_defaults_only_for_missing_keys()
    {
        var services = new ServiceCollection();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection().Build();

        services.AddCrestIdentityAuthentication(configuration);
        using var provider = services.BuildServiceProvider();

        var options = provider.GetRequiredService<IOptions<IdentityAuthenticationOptions>>().Value;
        options.MinPasswordLength.Should().Be(8);
        options.RequireDigit.Should().BeTrue();
        options.RequireLowercase.Should().BeTrue();
        options.RequireUppercase.Should().BeTrue();
        options.RequireNonAlphanumeric.Should().BeFalse();
        options.MaxAccessFailedCount.Should().Be(5);
        options.LockoutMinutes.Should().Be(15);
    }

    [Fact]
    public void Registration_applies_explicit_valid_configuration()
    {
        var services = new ServiceCollection();
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Identity:MinPasswordLength"] = "12",
                ["Identity:RequireDigit"] = "false",
                ["Identity:RequireLowercase"] = "false",
                ["Identity:RequireUppercase"] = "false",
                ["Identity:RequireNonAlphanumeric"] = "true",
                ["Identity:MaxAccessFailedCount"] = "3",
                ["Identity:LockoutMinutes"] = "30"
            })
            .Build();

        services.AddCrestIdentityAuthentication(configuration);
        using var provider = services.BuildServiceProvider();

        var options = provider.GetRequiredService<IOptions<IdentityAuthenticationOptions>>().Value;
        options.MinPasswordLength.Should().Be(12);
        options.RequireDigit.Should().BeFalse();
        options.RequireLowercase.Should().BeFalse();
        options.RequireUppercase.Should().BeFalse();
        options.RequireNonAlphanumeric.Should().BeTrue();
        options.MaxAccessFailedCount.Should().Be(3);
        options.LockoutMinutes.Should().Be(30);
    }

    [Theory]
    [InlineData("MinPasswordLength", "7")]
    [InlineData("MinPasswordLength", "129")]
    [InlineData("MaxAccessFailedCount", "0")]
    [InlineData("MaxAccessFailedCount", "-1")]
    [InlineData("LockoutMinutes", "0")]
    [InlineData("LockoutMinutes", "-1")]
    public void Identity_options_validate_shared_identity_limits_when_resolved(string key, string value)
    {
        var services = new ServiceCollection();
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [$"Identity:{key}"] = value })
            .Build();

        services.AddCrestIdentityAuthentication(configuration);
        using var provider = services.BuildServiceProvider();
        var action = () => provider.GetRequiredService<IOptions<IdentityAuthenticationOptions>>().Value;

        action.Should().Throw<OptionsValidationException>().WithMessage($"*Identity:{key}*");
    }

    [Theory]
    [InlineData("MinPasswordLength", "8")]
    [InlineData("MinPasswordLength", "128")]
    public void Registration_accepts_password_length_boundaries(string key, string value)
    {
        var services = new ServiceCollection();
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [$"Identity:{key}"] = value })
            .Build();

        services.AddCrestIdentityAuthentication(configuration);
        using var provider = services.BuildServiceProvider();

        provider.GetRequiredService<IOptions<IdentityAuthenticationOptions>>().Value.MinPasswordLength
            .Should().Be(int.Parse(value));
    }

    [Fact]
    public void Identity_options_reload_when_configuration_changes()
    {
        var configuration = new ConfigurationManager();
        configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Identity:MinPasswordLength"] = "10",
        });
        var services = new ServiceCollection();
        services.AddCrestIdentityAuthentication(configuration);
        using var provider = services.BuildServiceProvider();
        var monitor = provider.GetRequiredService<IOptionsMonitor<IdentityAuthenticationOptions>>();

        monitor.CurrentValue.MinPasswordLength.Should().Be(10);

        configuration["Identity:MinPasswordLength"] = "12";
        ((IConfigurationRoot)configuration).Reload();

        monitor.CurrentValue.MinPasswordLength.Should().Be(12);
    }

    [Fact]
    public void Identity_configuration_applies_only_to_the_default_options_name()
    {
        var services = new ServiceCollection();
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Identity:MinPasswordLength"] = "14",
            })
            .Build();

        services.AddCrestIdentityAuthentication(configuration);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var snapshot = scope.ServiceProvider.GetRequiredService<IOptionsSnapshot<IdentityAuthenticationOptions>>();

        snapshot.Value.MinPasswordLength.Should().Be(14);
        snapshot.Get("other").MinPasswordLength.Should().Be(8,
            "configuration binding must not leak into unrelated named options");
    }

    [Fact]
    public void Reloaded_identity_options_still_reject_invalid_thresholds_with_the_key()
    {
        var configuration = new ConfigurationManager();
        configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Identity:LockoutMinutes"] = "15",
        });
        var services = new ServiceCollection();
        services.AddCrestIdentityAuthentication(configuration);
        using var provider = services.BuildServiceProvider();
        var monitor = provider.GetRequiredService<IOptionsMonitor<IdentityAuthenticationOptions>>();
        monitor.CurrentValue.LockoutMinutes.Should().Be(15);

        configuration["Identity:LockoutMinutes"] = "0";

        var reload = () => ((IConfigurationRoot)configuration).Reload();
        var reloadFailure = reload.Should().Throw<AggregateException>(
            "the monitor revalidates reloaded options immediately instead of serving an invalid value").Which;
        reloadFailure.InnerExceptions.Should().ContainSingle()
            .Which.Should().BeOfType<OptionsValidationException>()
            .Which.Message.Should().Contain("Identity:LockoutMinutes");

        var action = () => monitor.CurrentValue;
        action.Should().Throw<OptionsValidationException>().WithMessage("*Identity:LockoutMinutes*");
    }
}
