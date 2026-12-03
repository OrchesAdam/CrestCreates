using CrestCreates.Logging.Extensions;
using CrestCreates.Logging.Options;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace CrestCreates.Logging.Tests.Extensions;

public class CrestLoggingServiceCollectionExtensionsTests
{
    [Fact]
    public void AddCrestLogging_WithConfiguration_BindsOptionsAndHttpContextAccessor()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [$"{CrestLoggingOptions.SectionName}:MinimumLevel"] = "Debug",
                [$"{CrestLoggingOptions.SectionName}:EnableConsole"] = "false",
                [$"{CrestLoggingOptions.SectionName}:FilePath"] = "logs/test-.txt"
            })
            .Build();

        var services = new ServiceCollection();

        services.AddCrestLogging(configuration);

        var serviceProvider = services.BuildServiceProvider();
        var options = serviceProvider.GetRequiredService<IOptions<CrestLoggingOptions>>().Value;

        options.MinimumLevel.Should().Be(Microsoft.Extensions.Logging.LogLevel.Debug);
        options.EnableConsole.Should().BeFalse();
        options.FilePath.Should().Be("logs/test-.txt");
        serviceProvider.GetRequiredService<IHttpContextAccessor>().Should().NotBeNull();
    }

    [Fact]
    public void Configured_overrides_merge_with_built_in_defaults()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [$"{CrestLoggingOptions.SectionName}:Overrides:Custom.Category"] = "Debug",
                [$"{CrestLoggingOptions.SectionName}:Overrides:Microsoft"] = "Error",
            })
            .Build();
        var services = new ServiceCollection();
        services.AddCrestLogging(configuration);

        using var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptions<CrestLoggingOptions>>().Value;

        options.Overrides["Custom.Category"].Should().Be(Microsoft.Extensions.Logging.LogLevel.Debug);
        options.Overrides["Microsoft"].Should().Be(Microsoft.Extensions.Logging.LogLevel.Error);
        options.Overrides["Microsoft.AspNetCore"].Should().Be(Microsoft.Extensions.Logging.LogLevel.Warning);
        options.Overrides["System"].Should().Be(Microsoft.Extensions.Logging.LogLevel.Warning);
    }

    [Fact]
    public void Invalid_override_names_the_full_configuration_key()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [$"{CrestLoggingOptions.SectionName}:Overrides:Custom.Category"] = "invalid-level",
            })
            .Build();
        var services = new ServiceCollection();
        services.AddCrestLogging(configuration);

        using var provider = services.BuildServiceProvider();
        var action = () => provider.GetRequiredService<IOptions<CrestLoggingOptions>>().Value;

        action.Should().Throw<InvalidOperationException>()
            .WithMessage("*CrestLogging:Overrides:Custom.Category*");
    }

    [Theory]
    [InlineData("EnableFile")]
    [InlineData("MinimumLevel")]
    public void Explicit_blank_logging_value_names_the_configuration_key(string key)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [$"{CrestLoggingOptions.SectionName}:{key}"] = " ",
            })
            .Build();
        var options = new CrestLoggingOptions();

        var action = () => options.Read(configuration);

        action.Should().Throw<InvalidOperationException>()
            .WithMessage($"*{CrestLoggingOptions.SectionName}:{key}*invalid*");
    }

    [Theory]
    [InlineData("MinimumLevel")]
    [InlineData("Overrides:Custom.Category")]
    public void None_logging_level_is_rejected_as_unsupported(string key)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [$"{CrestLoggingOptions.SectionName}:{key}"] = "None",
            })
            .Build();

        var action = () => new CrestLoggingOptions().Read(configuration);

        action.Should().Throw<InvalidOperationException>()
            .WithMessage($"*{CrestLoggingOptions.SectionName}:{key}*");
    }

    [Fact]
    public void Explicit_json_null_removes_file_limits_while_missing_keys_keep_defaults()
    {
        using var json = new System.IO.MemoryStream(
            System.Text.Encoding.UTF8.GetBytes("""
                {"CrestLogging":{"EnableFile":true,"FileSizeLimitBytes":null,"RetainedFileCountLimit":null}}
                """));
        var configuration = new ConfigurationBuilder().AddJsonStream(json).Build();
        var options = new CrestLoggingOptions();
        options.Read(configuration);

        options.FileSizeLimitBytes.Should().BeNull();
        options.RetainedFileCountLimit.Should().BeNull();

        var missing = new CrestLoggingOptions();
        missing.Read(new ConfigurationBuilder().Build());
        missing.FileSizeLimitBytes.Should().Be(10 * 1024 * 1024);
        missing.RetainedFileCountLimit.Should().Be(7);
    }

    [Fact]
    public void AddCrestLogging_WithAction_ConfiguresOptions()
    {
        var services = new ServiceCollection();

        services.AddCrestLogging(options =>
        {
            options.ApplicationName = "Logging.Tests";
            options.EnableFile = false;
        });

        var serviceProvider = services.BuildServiceProvider();
        var options = serviceProvider.GetRequiredService<IOptions<CrestLoggingOptions>>().Value;

        options.ApplicationName.Should().Be("Logging.Tests");
        options.EnableFile.Should().BeFalse();
    }

    [Fact]
    public void Logging_options_use_the_final_configuration_service()
    {
        var initialConfiguration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [$"{CrestLoggingOptions.SectionName}:MinimumLevel"] = "Debug",
            })
            .Build();
        var finalConfiguration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [$"{CrestLoggingOptions.SectionName}:MinimumLevel"] = "Warning",
            })
            .Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(finalConfiguration);

        services.AddCrestLogging(initialConfiguration);
        using var provider = services.BuildServiceProvider();

        provider.GetRequiredService<IOptions<CrestLoggingOptions>>().Value.MinimumLevel
            .Should().Be(Microsoft.Extensions.Logging.LogLevel.Warning);
    }

    [Fact]
    public void Logging_options_reload_when_configuration_changes()
    {
        var configuration = new ConfigurationManager();
        configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            [$"{CrestLoggingOptions.SectionName}:MinimumLevel"] = "Information",
        });
        var services = new ServiceCollection();
        services.AddCrestLogging(configuration);
        using var provider = services.BuildServiceProvider();
        var monitor = provider.GetRequiredService<IOptionsMonitor<CrestLoggingOptions>>();

        monitor.CurrentValue.MinimumLevel.Should().Be(Microsoft.Extensions.Logging.LogLevel.Information);

        configuration[$"{CrestLoggingOptions.SectionName}:MinimumLevel"] = "Debug";
        ((IConfigurationRoot)configuration).Reload();

        monitor.CurrentValue.MinimumLevel.Should().Be(Microsoft.Extensions.Logging.LogLevel.Debug);
    }

    [Fact]
    public void Logging_configuration_applies_only_to_the_default_options_name()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [$"{CrestLoggingOptions.SectionName}:EnableConsole"] = "false",
            })
            .Build();
        var services = new ServiceCollection();
        services.AddCrestLogging(configuration);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var snapshot = scope.ServiceProvider.GetRequiredService<IOptionsSnapshot<CrestLoggingOptions>>();

        snapshot.Value.EnableConsole.Should().BeFalse();
        snapshot.Get("other").EnableConsole.Should().BeTrue(
            "configuration binding must not leak into unrelated named options");
    }
}
