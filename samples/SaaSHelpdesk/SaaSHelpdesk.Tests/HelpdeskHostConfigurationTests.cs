using System;
using System.Collections.Generic;
using System.Linq;
using CrestCreates.Infrastructure.Authorization;
using CrestCreates.Data.EFCore;
using CrestCreates.Logging.Options;
using CrestCreates.Web;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Moq;
using SaaSHelpdesk.Tests.Fixtures;
using SaaSHelpdesk.Web;
using Xunit;

namespace SaaSHelpdesk.Tests;

public class HelpdeskHostOptionsValidatorTests
{
    private static HelpdeskHostOptions ValidOptions()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Default"] = "Host=localhost;Database=helpdesk;Username=test;Search Path=public",
            ["SeedIdentity:TenantId"] = "host",
            ["SeedIdentity:RoleName"] = "Administrators",
            ["SeedIdentity:UserName"] = "admin",
            ["SeedIdentity:Email"] = "admin@helpdesk.local",
            ["SeedIdentity:Password"] = "Admin123!",
            ["CrestLogging:EnableFile"] = "false",
            ["CrestLogging:FilePath"] = "",
            ["OpenIddict:EnableDevelopmentEphemeralKeys"] = "true",
            ["OpenIddict:Issuer"] = "https://localhost",
        }).Build();
        var options = new HelpdeskHostOptions();
        options.Read(configuration);
        return options;
    }

    private static HelpdeskHostOptionsValidator Validator()
    {
        var environment = new Mock<IHostEnvironment>();
        environment.SetupGet(value => value.EnvironmentName).Returns(Environments.Development);
        return new HelpdeskHostOptionsValidator(
            environment.Object,
            new PasswordPolicyValidator(Options.Create(new IdentityAuthenticationOptions())));
    }

    [Fact]
    public void Valid_required_configuration_passes()
    {
        Validator().Validate(null, ValidOptions()).Succeeded.Should().BeTrue();
    }

    [Fact]
    public void Public_bootstrap_password_is_rejected_outside_development()
    {
        var environment = new Mock<IHostEnvironment>();
        environment.SetupGet(value => value.EnvironmentName).Returns(Environments.Production);
        var options = ValidOptions();
        var result = new HelpdeskHostOptionsValidator(
            environment.Object,
            new PasswordPolicyValidator(Options.Create(new IdentityAuthenticationOptions()))).Validate(null, options);

        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("SeedIdentity:Password");
        result.FailureMessage.Should().NotContain("Admin123!");
    }

    [Fact]
    public void Disabled_file_logging_does_not_require_a_path()
    {
        var options = new CrestLoggingOptions { EnableFile = false, FilePath = string.Empty };

        var validate = options.ValidateSinkConfiguration;

        validate.Should().NotThrow();
    }

    [Fact]
    public void Enabled_file_logging_requires_its_configuration_key()
    {
        var options = new CrestLoggingOptions { EnableFile = true, FilePath = string.Empty };

        var validate = options.ValidateSinkConfiguration;

        validate.Should().Throw<InvalidOperationException>().WithMessage("*CrestLogging:FilePath*");
    }

    [Fact]
    public void Certificate_configuration_is_required_only_without_development_keys()
    {
        var options = ValidOptions();
        options.OpenIddict.EnableDevelopmentEphemeralKeys = false;

        var result = Validator().Validate(null, options);

        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("OpenIddict:SigningCertificateFiles");
        result.FailureMessage.Should().Contain("OpenIddict:EncryptionCertificateFiles");
    }

    [Theory]
    [InlineData("SeedIdentity:TenantId", 64)]
    [InlineData("SeedIdentity:RoleName", 64)]
    [InlineData("SeedIdentity:UserName", 64)]
    [InlineData("SeedIdentity:Email", 256)]
    public void Seed_identity_fields_longer_than_database_columns_are_rejected(string key, int maximumLength)
    {
        var options = ValidOptions();
        switch (key)
        {
            case "SeedIdentity:TenantId": options.SeedIdentity.TenantId = new string('t', maximumLength + 1); break;
            case "SeedIdentity:RoleName": options.SeedIdentity.RoleName = new string('r', maximumLength + 1); break;
            case "SeedIdentity:UserName": options.SeedIdentity.UserName = new string('u', maximumLength + 1); break;
            default: options.SeedIdentity.Email = new string('e', maximumLength - 10) + "@test.local"; break;
        }

        var result = Validator().Validate(null, options);

        result.FailureMessage.Should().Contain(key);
    }

    [Fact]
    public void Reserved_customer_portal_role_cannot_be_the_seed_administrator_role()
    {
        var options = ValidOptions();
        options.SeedIdentity.RoleName = SaaSHelpdesk.Domain.Shared.Permissions.HelpdeskPermissions.CustomerPortal.ApiKeyRoleName;

        var result = Validator().Validate(null, options);

        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("SeedIdentity:RoleName");
    }

    [Fact]
    public void Seed_password_with_surrounding_whitespace_is_rejected()
    {
        var options = ValidOptions();
        options.SeedIdentity.Password = " Admin123! ";

        var result = Validator().Validate(null, options);

        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("SeedIdentity:Password");
    }

    [Theory]
    [InlineData("CrestLogging:FileSizeLimitBytes")]
    [InlineData("CrestLogging:RetainedFileCountLimit")]
    public void Enabled_file_logging_rejects_non_positive_limits(string key)
    {
        var options = new CrestLoggingOptions { EnableFile = true, FilePath = "logs/test-.txt" };
        if (key.EndsWith("FileSizeLimitBytes", StringComparison.Ordinal))
        {
            options.FileSizeLimitBytes = 0;
        }
        else
        {
            options.RetainedFileCountLimit = 0;
        }

        var validate = options.ValidateSinkConfiguration;

        validate.Should().Throw<InvalidOperationException>().WithMessage($"*{key}*");
    }

    [Fact]
    public void Disabled_file_logging_ignores_malformed_file_limits()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["CrestLogging:EnableFile"] = "false",
            ["CrestLogging:FileSizeLimitBytes"] = "not-a-number",
            ["CrestLogging:RetainedFileCountLimit"] = "not-a-number",
        }).Build();
        var options = new CrestLoggingOptions();

        options.Read(configuration);
        var validate = options.ValidateSinkConfiguration;

        validate.Should().NotThrow();
    }

    [Theory]
    [InlineData("OpenIddict:AccessTokenLifetimeMinutes")]
    [InlineData("OpenIddict:RefreshTokenLifetimeDays")]
    public void Invalid_openid_lifetimes_name_the_configuration_key(string key)
    {
        var options = ValidOptions();
        if (key == "OpenIddict:AccessTokenLifetimeMinutes")
        {
            options.OpenIddict.AccessTokenLifetimeMinutes = 0;
        }
        else
        {
            options.OpenIddict.RefreshTokenLifetimeDays = 0;
        }

        var result = Validator().Validate(null, options);

        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain(key);
    }
}

public class HelpdeskHostConfigurationStartupTests
{
    [Fact]
    public void Missing_required_host_configuration_fails_startup_with_the_key()
    {
        using var factory = InvalidConfigurationFactory(("ConnectionStrings:Default", ""));

        var exception = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        exception.ToString().Should().Contain("ConnectionStrings:Default");
    }

    [Fact]
    public void Enabled_file_logging_without_path_fails_before_database_initialization()
    {
        using var factory = InvalidConfigurationFactory(
            ("ConnectionStrings:Default", "Host=127.0.0.1;Port=1;Database=unreachable;Username=test"),
            ("CrestLogging:EnableFile", "true"),
            ("CrestLogging:FilePath", ""));

        var exception = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        exception.ToString().Should().Contain("CrestLogging:FilePath");
        exception.ToString().Should().NotContain("Npgsql");
    }

    [Fact]
    public void Missing_search_path_fails_before_database_initialization()
    {
        var migrationCounter = new MigrationSeedCallCounter();
        using var factory = new WebApplicationFactory<global::Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(Environments.Development);
            builder.ConfigureAppConfiguration((_, source) => source.AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["ConnectionStrings:Default"] = "Host=127.0.0.1;Port=1;Database=unreachable;Username=test",
                    ["SeedIdentity:TenantId"] = "host",
                    ["SeedIdentity:RoleName"] = "Administrators",
                    ["SeedIdentity:UserName"] = "admin",
                    ["SeedIdentity:Email"] = "admin@helpdesk.local",
                    ["SeedIdentity:Password"] = "Admin123!",
                    ["OpenIddict:EnableDevelopmentEphemeralKeys"] = "true",
                    ["OpenIddict:Issuer"] = "https://localhost",
                }));
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton(migrationCounter);
                services.RemoveAll<HostMigrationAndSeedRunner>();
                services.AddSingleton<HostMigrationAndSeedRunner>(provider => new CountedHostMigrationAndSeedRunner(
                    provider.GetRequiredService<IEnumerable<Type>>(),
                    provider.GetRequiredService<Microsoft.Extensions.Logging.ILogger<HostMigrationAndSeedRunner>>(),
                    migrationCounter));
            });
        });

        var exception = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        exception.ToString().Should().Contain("ConnectionStrings:Default");
        exception.ToString().Should().Contain("SearchPath");
        exception.ToString().Should().NotContain("Npgsql");
        migrationCounter.Count.Should().Be(0);
    }

    [Fact]
    public void Missing_seed_password_fails_startup_without_printing_other_credentials()
    {
        const string databasePassword = "DatabaseSecret123!";
        using var factory = InvalidConfigurationFactory(
            ("ConnectionStrings:Default", $"Host=localhost;Database=helpdesk;Username=test;Password={databasePassword}"),
            ("SeedIdentity:Password", ""));

        var exception = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        exception.ToString().Should().Contain("SeedIdentity:Password");
        exception.ToString().Should().NotContain(databasePassword);
        exception.ToString().Should().NotContain("Admin123!");
    }

    [Fact]
    public void Invalid_connection_string_fails_startup_without_printing_credentials()
    {
        const string password = "ConnectionSecret123!";
        using var factory = InvalidConfigurationFactory(
            ("ConnectionStrings:Default", $"Host=localhost;Database=helpdesk;Username=test;Password={password};NotAKeyword=value"));

        var exception = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        exception.ToString().Should().Contain("ConnectionStrings:Default");
        exception.ToString().Should().NotContain(password);
    }

    [Fact]
    public void Malformed_scalar_fails_with_the_key_without_printing_the_value()
    {
        const string sentinel = "MalformedConfigurationSecret123!";
        using var factory = InvalidConfigurationFactory(("Identity:MinPasswordLength", sentinel));

        var exception = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        exception.ToString().Should().Contain("Identity:MinPasswordLength");
        exception.ToString().Should().NotContain(sentinel);
    }

    [Theory]
    [InlineData(nameof(IdentityAuthenticationOptions.MinPasswordLength), 7)]
    [InlineData(nameof(IdentityAuthenticationOptions.MinPasswordLength), 129)]
    [InlineData(nameof(IdentityAuthenticationOptions.MaxAccessFailedCount), 0)]
    [InlineData(nameof(IdentityAuthenticationOptions.LockoutMinutes), 0)]
    public void Invalid_effective_identity_options_fail_before_migration_and_seeding(string property, int value)
    {
        var migrationCounter = new MigrationSeedCallCounter();
        using var factory = ValidConfigurationFactory(
            services => services.PostConfigure<IdentityAuthenticationOptions>(options =>
            {
                switch (property)
                {
                    case nameof(IdentityAuthenticationOptions.MinPasswordLength):
                        options.MinPasswordLength = value;
                        break;
                    case nameof(IdentityAuthenticationOptions.MaxAccessFailedCount):
                        options.MaxAccessFailedCount = value;
                        break;
                    case nameof(IdentityAuthenticationOptions.LockoutMinutes):
                        options.LockoutMinutes = value;
                        break;
                }
            }),
            migrationCounter);

        var exception = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        var validation = Assert.IsType<OptionsValidationException>(exception.GetBaseException());
        validation.OptionsType.Should().Be<IdentityAuthenticationOptions>();
        validation.Failures.Should().ContainSingle(failure => failure.Contains($"Identity:{property}"));
        migrationCounter.Count.Should().Be(0);
    }

    [Fact]
    public void PostConfigure_can_correct_the_bound_identity_value_before_preflight()
    {
        var migrationCounter = new MigrationSeedCallCounter();
        using var factory = ValidConfigurationFactory(
            services =>
            {
                services.PostConfigure<IdentityAuthenticationOptions>(options => options.MinPasswordLength = 8);
                // Stop the host during preflight without reaching the database.
                services.PostConfigure<HelpdeskHostOptions>(options => options.ConnectionString = null);
            },
            migrationCounter,
            ("Identity:MinPasswordLength", "7"));

        var exception = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        var validation = Assert.IsType<OptionsValidationException>(exception.GetBaseException());
        validation.OptionsType.Should().Be<HelpdeskHostOptions>();
        validation.Failures.Should().ContainSingle().Which.Should().Contain("ConnectionStrings:Default");
        migrationCounter.Count.Should().Be(0);
    }

    [Theory]
    [InlineData("CrestLogging:FileSizeLimitBytes")]
    [InlineData("CrestLogging:RetainedFileCountLimit")]
    public void Enabled_file_logging_with_invalid_limit_fails_before_database_initialization(string key)
    {
        using var factory = InvalidConfigurationFactory(
            ("ConnectionStrings:Default", "Host=127.0.0.1;Port=1;Database=unreachable;Username=test"),
            ("CrestLogging:EnableFile", "true"),
            ("CrestLogging:FilePath", "logs/test-.txt"),
            (key, "0"));

        var exception = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        exception.ToString().Should().Contain(key);
        exception.ToString().Should().NotContain("Npgsql");
    }

    [Fact]
    public void Invalid_openid_issuer_fails_before_database_initialization()
    {
        using var factory = InvalidConfigurationFactory(
            ("ConnectionStrings:Default", "Host=127.0.0.1;Port=1;Database=unreachable;Username=test"),
            ("OpenIddict:EnableDevelopmentEphemeralKeys", "true"),
            ("OpenIddict:Issuer", "not-an-absolute-uri"));

        var exception = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        exception.ToString().Should().Contain("OpenIddict:Issuer");
        exception.ToString().Should().NotContain("Npgsql");
    }

    [Fact]
    public void Effective_server_issuer_mismatch_fails_before_database_initialization()
    {
        var migrationCounter = new MigrationSeedCallCounter();
        using var factory = new WebApplicationFactory<global::Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(Environments.Development);
            builder.ConfigureAppConfiguration((_, source) => source.AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["ConnectionStrings:Default"] = "Host=127.0.0.1;Port=1;Database=unreachable;Username=test;SearchPath=public",
                    ["SeedIdentity:TenantId"] = "host",
                    ["SeedIdentity:RoleName"] = "Administrators",
                    ["SeedIdentity:UserName"] = "admin",
                    ["SeedIdentity:Email"] = "admin@helpdesk.local",
                    ["SeedIdentity:Password"] = "Admin123!",
                    ["OpenIddict:EnableDevelopmentEphemeralKeys"] = "true",
                    ["OpenIddict:Issuer"] = "https://configured.example",
                }));
            builder.ConfigureServices(services => services.Configure<OpenIddict.Server.OpenIddictServerOptions>(
                options => options.Issuer = new Uri("https://effective.example")));
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton(migrationCounter);
                services.RemoveAll<HostMigrationAndSeedRunner>();
                services.AddSingleton<HostMigrationAndSeedRunner>(provider => new CountedHostMigrationAndSeedRunner(
                    provider.GetRequiredService<IEnumerable<Type>>(),
                    provider.GetRequiredService<Microsoft.Extensions.Logging.ILogger<HostMigrationAndSeedRunner>>(),
                    migrationCounter));
            });
        });

        var exception = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        exception.Message.Should().Contain("does not match the effective OpenIddict server issuer");
        exception.ToString().Should().NotContain("Npgsql");
        migrationCounter.Count.Should().Be(0);
    }

    [Fact]
    public void OpenIddict_options_use_configuration_added_after_service_registration()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = Environments.Development,
        });
        builder.Host.UseDefaultServiceProvider(options =>
        {
            options.ValidateOnBuild = false;
            options.ValidateScopes = false;
        });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["OpenIddict:EnableDevelopmentEphemeralKeys"] = "true",
        });
        builder.AddCrestWeb();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["OpenIddict:Issuer"] = "https://late.example",
        });

        using var app = builder.Build();
        var options = app.Services.GetRequiredService<
            Microsoft.Extensions.Options.IOptionsFactory<OpenIddict.Server.OpenIddictServerOptions>>()
            .Create(Microsoft.Extensions.Options.Options.DefaultName);

        options.Issuer.Should().Be(new Uri("https://late.example"));
    }

    [Fact]
    public void Invalid_certificate_fails_before_database_initialization_with_the_configuration_key()
    {
        using var factory = InvalidConfigurationFactory(
            ("ConnectionStrings:Default", "Host=127.0.0.1;Port=1;Database=unreachable;Username=test"),
            ("OpenIddict:EnableDevelopmentEphemeralKeys", "false"),
            ("OpenIddict:SigningCertificateFiles:0:Path", "/missing/helpdesk-signing.pfx"),
            ("OpenIddict:EncryptionCertificateFiles:0:Path", "/missing/helpdesk-encryption.pfx"));

        var exception = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        exception.ToString().Should().Contain("OpenIddict:SigningCertificateFiles[0]");
        exception.ToString().Should().NotContain("Npgsql");
    }

    [Fact]
    public void PostConfigure_cannot_bypass_host_preflight_before_database_initialization()
    {
        var migrationCounter = new MigrationSeedCallCounter();
        using var factory = ValidConfigurationFactory(
            services => services.PostConfigure<HelpdeskHostOptions>(options => options.SeedIdentity.Password = ""),
            migrationCounter);

        var exception = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        exception.ToString().Should().Contain("SeedIdentity:Password");
        exception.ToString().Should().NotContain("Npgsql");
        migrationCounter.Count.Should().Be(0);
    }

    [Fact]
    public void PostConfigure_cannot_divert_execution_from_the_validated_configuration()
    {
        var migrationCounter = new MigrationSeedCallCounter();
        using var factory = ValidConfigurationFactory(
            services => services.PostConfigure<HelpdeskHostOptions>(options =>
                options.ConnectionString = "Host=127.0.0.1;Port=1;Database=other;Username=test;SearchPath=public"),
            migrationCounter);

        var exception = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        exception.ToString().Should().Contain("ConnectionStrings:Default");
        exception.ToString().Should().NotContain("Npgsql");
        migrationCounter.Count.Should().Be(0);
    }

    [Fact]
    public void Fragment_only_issuer_difference_fails_preflight_before_database_initialization()
    {
        var migrationCounter = new MigrationSeedCallCounter();
        using var factory = ValidConfigurationFactory(
            services => services.PostConfigure<OpenIddict.Server.OpenIddictServerOptions>(
                options => options.Issuer = new Uri("https://localhost/#fragment")),
            migrationCounter);

        var exception = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        exception.ToString().Should().Contain("OpenIddict:Issuer");
        exception.ToString().Should().NotContain("Npgsql");
        migrationCounter.Count.Should().Be(0);
    }

    [Fact]
    public void Preflight_reads_the_same_di_configuration_as_the_migrator_and_seeders()
    {
        var migrationCounter = new MigrationSeedCallCounter();
        using var factory = new WebApplicationFactory<global::Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(Environments.Development);
            builder.ConfigureAppConfiguration((_, source) => source.AddInMemoryCollection(ValidConfiguration()));
            builder.ConfigureTestServices(services =>
            {
                // Simulate a host override that replaces the DI configuration service after
                // registration: preflight must follow the DI instance, not a captured copy.
                services.RemoveAll<IConfiguration>();
                services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(
                    new Dictionary<string, string?>
                    {
                        ["OpenIddict:EnableDevelopmentEphemeralKeys"] = "true",
                        ["OpenIddict:Issuer"] = "https://localhost",
                    }).Build());
                services.AddSingleton(migrationCounter);
                services.RemoveAll<HostMigrationAndSeedRunner>();
                services.AddSingleton<HostMigrationAndSeedRunner>(provider => new CountedHostMigrationAndSeedRunner(
                    provider.GetRequiredService<IEnumerable<Type>>(),
                    provider.GetRequiredService<Microsoft.Extensions.Logging.ILogger<HostMigrationAndSeedRunner>>(),
                    migrationCounter));
            });
        });

        var exception = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        exception.ToString().Should().Contain("ConnectionStrings:Default");
        exception.ToString().Should().NotContain("Npgsql");
        migrationCounter.Count.Should().Be(0);
    }

    private static Dictionary<string, string?> ValidConfiguration() => new()
    {
        ["ConnectionStrings:Default"] = "Host=127.0.0.1;Port=1;Database=unreachable;Username=test;SearchPath=public",
        ["SeedIdentity:TenantId"] = "host",
        ["SeedIdentity:RoleName"] = "Administrators",
        ["SeedIdentity:UserName"] = "admin",
        ["SeedIdentity:Email"] = "admin@helpdesk.local",
        ["SeedIdentity:Password"] = "Admin123!",
        ["OpenIddict:EnableDevelopmentEphemeralKeys"] = "true",
        ["OpenIddict:Issuer"] = "https://localhost",
    };

    private static WebApplicationFactory<global::Program> ValidConfigurationFactory(
        Action<IServiceCollection> configureServices,
        MigrationSeedCallCounter migrationCounter,
        params (string Key, string? Value)[] overrides)
        => new WebApplicationFactory<global::Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(Environments.Development);
            builder.ConfigureAppConfiguration((_, source) =>
            {
                var configuration = ValidConfiguration();
                foreach (var (key, value) in overrides)
                {
                    configuration[key] = value;
                }
                source.AddInMemoryCollection(configuration);
            });
            builder.ConfigureServices(configureServices);
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton(migrationCounter);
                services.RemoveAll<HostMigrationAndSeedRunner>();
                services.AddSingleton<HostMigrationAndSeedRunner>(provider => new CountedHostMigrationAndSeedRunner(
                    provider.GetRequiredService<IEnumerable<Type>>(),
                    provider.GetRequiredService<Microsoft.Extensions.Logging.ILogger<HostMigrationAndSeedRunner>>(),
                    migrationCounter));
            });
        });

    private static WebApplicationFactory<global::Program> InvalidConfigurationFactory(
        params (string Key, string Value)[] configuration)
        => new WebApplicationFactory<global::Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(Environments.Development);
            builder.ConfigureAppConfiguration((_, source) => source.AddInMemoryCollection(
                configuration.ToDictionary(entry => entry.Key, entry => (string?)entry.Value)));
        });
}
