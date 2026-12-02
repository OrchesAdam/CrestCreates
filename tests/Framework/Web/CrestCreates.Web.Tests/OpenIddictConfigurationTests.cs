using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.MultiTenancy.Abstract;
using CrestCreates.Web;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using OpenIddict.Abstractions;
using static OpenIddict.Abstractions.OpenIddictConstants;
using CrestCreates.AspNetCore.Authentication.OpenIddict;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Xunit;
using ServerOptions = OpenIddict.Server.OpenIddictServerOptions;

namespace CrestCreates.Web.Tests;

public class OpenIddictConfigurationTests
{
    [Fact]
    public async Task Production_host_cannot_start_without_keys()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Production });
        builder.Services.AddOpenIddictServer();
        await using var app = builder.Build();
        await Assert.ThrowsAsync<InvalidOperationException>(() => app.StartAsync());
    }

    [Theory]
    [InlineData("Production", true, false)]
    [InlineData("Staging", true, false)]
    [InlineData("Production", false, true)]
    [InlineData("Staging", false, true)]
    public void Development_optins_require_actual_development_environment(string environment, bool ephemeral, bool publicClient)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment });
        builder.Services.AddOpenIddictServer(o =>
        {
            o.EnableDevelopmentEphemeralKeys = ephemeral;
            o.EnableDevelopmentPublicPasswordClient = publicClient;
        });
        using var provider = builder.Services.BuildServiceProvider();
        var exception = Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<IOptionsMonitor<ServerOptions>>().CurrentValue);
        Assert.Contains("Development", exception.Message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Module_and_extension_share_one_registration_in_both_orders(bool moduleFirst)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Development });
        var module = new OpenIddictModule();
        if (moduleFirst) module.OnConfigureServices(builder.Services);
        builder.Services.AddOpenIddictServer(o =>
        {
            o.EnableDevelopmentEphemeralKeys = true;
            o.Issuer = "https://issuer.example.test/";
            o.EnableClientCredentialsFlow = false;
        });
        if (!moduleFirst) module.OnConfigureServices(builder.Services);
        using var provider = builder.Services.BuildServiceProvider();
        var server = provider.GetRequiredService<IOptionsMonitor<ServerOptions>>().CurrentValue;
        Assert.Single(server.SigningCredentials);
        Assert.Single(server.EncryptionCredentials);
        Assert.Equal(new Uri("https://issuer.example.test/"), server.Issuer);
        Assert.DoesNotContain(GrantTypes.ClientCredentials, server.GrantTypes);
        Assert.Contains(GrantTypes.AuthorizationCode, server.GrantTypes);
        Assert.Contains(ResponseTypes.Code, server.ResponseTypes);
        Assert.Single(builder.Services, x => x.ServiceType == typeof(IDataSeeder) && x.ImplementationType == typeof(HostOpenIddictDataSeeder));
    }

    [Fact]
    public void Development_without_optin_also_requires_keys()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Development });
        builder.Services.AddOpenIddictServer();
        using var provider = builder.Services.BuildServiceProvider();
        Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<IOptionsMonitor<ServerOptions>>().CurrentValue);
    }

    [Theory]
    [InlineData(true, X509KeyUsageFlags.KeyEncipherment)]
    [InlineData(false, X509KeyUsageFlags.DigitalSignature)]
    public void Certificate_key_usage_must_allow_its_configured_purpose(bool signing, X509KeyUsageFlags usage)
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=wrong-usage-fixture", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(usage, true));
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(2));
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Development });
        builder.Services.AddOpenIddictServer(o =>
        {
            o.EnableDevelopmentEphemeralKeys = true;
            if (signing) o.SigningCertificates.Add(certificate);
            else o.EncryptionCertificates.Add(certificate);
        });
        using var provider = builder.Services.BuildServiceProvider();
        var exception = Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<IOptionsMonitor<ServerOptions>>().CurrentValue);
        Assert.Contains("key usage", exception.Message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Expired_certificate_preferred_over_RSA_fails_startup_without_disclosing_material(bool signing)
    {
        using var rsa = RSA.Create(2048);
        using var certificate = new CertificateRequest("CN=PRIVATE_CERTIFICATE_SUBJECT", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-3), DateTimeOffset.UtcNow.AddDays(-1));
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Production });
        builder.Services.AddOpenIddictServer(o =>
        {
            o.SigningKeys.Add(new Microsoft.IdentityModel.Tokens.RsaSecurityKey(rsa));
            o.EncryptionKeys.Add(new Microsoft.IdentityModel.Tokens.RsaSecurityKey(rsa));
            if (signing) o.SigningCertificates.Add(certificate);
            else o.EncryptionCertificates.Add(certificate);
        });
        await using var app = builder.Build();
        var exception = await Assert.ThrowsAsync<OptionsValidationException>(() => app.StartAsync());
        Assert.Equal($"OpenIddict selected {(signing ? "signing" : "encryption")} certificate is outside its validity period.", Assert.Single(exception.Failures));
        Assert.DoesNotContain("PRIVATE_", exception.ToString());
        Assert.DoesNotContain(certificate.Thumbprint, exception.ToString());
        Assert.Null(exception.InnerException);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Mixed_certificate_and_RSA_preserve_official_selection(bool future)
    {
        using var rsa = RSA.Create(2048);
        using var certificate = new CertificateRequest("CN=mixed-fixture", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(future ? 1 : -1), DateTimeOffset.UtcNow.AddDays(3));
        var key = new Microsoft.IdentityModel.Tokens.RsaSecurityKey(rsa) { KeyId = "current-rsa" };
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Production });
        builder.Services.AddOpenIddictServer(o =>
        {
            o.SigningKeys.Add(key);
            o.EncryptionKeys.Add(key);
            o.SigningCertificates.Add(certificate);
            o.EncryptionCertificates.Add(certificate);
        });
        using var provider = builder.Services.BuildServiceProvider();
        var server = provider.GetRequiredService<IOptionsMonitor<ServerOptions>>().CurrentValue;
        Assert.Equal(future ? key.KeyId : certificate.Thumbprint, server.SigningCredentials[0].Key.KeyId);
        Assert.Equal(future ? key.KeyId : certificate.Thumbprint, server.EncryptionCredentials[0].Key.KeyId);
        Assert.Equal(2, server.SigningCredentials.Count);
        Assert.Equal(2, server.EncryptionCredentials.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Final_validation_runs_after_host_postconfigure_and_rejects_future_selected_certificate(bool signing)
    {
        using var rsa = RSA.Create(2048);
        using var certificate = new CertificateRequest("CN=future-fixture", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(1), DateTimeOffset.UtcNow.AddDays(3));
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Production });
        builder.Services.AddOpenIddictServer(o =>
        {
            o.SigningKeys.Add(new Microsoft.IdentityModel.Tokens.RsaSecurityKey(rsa));
            o.EncryptionKeys.Add(new Microsoft.IdentityModel.Tokens.RsaSecurityKey(rsa));
        });
        builder.Services.PostConfigure<ServerOptions>(o =>
        {
            var key = new Microsoft.IdentityModel.Tokens.X509SecurityKey(certificate);
            if (signing) o.SigningCredentials.Insert(0, new Microsoft.IdentityModel.Tokens.SigningCredentials(key, Microsoft.IdentityModel.Tokens.SecurityAlgorithms.RsaSha256));
            else o.EncryptionCredentials.Insert(0, new Microsoft.IdentityModel.Tokens.EncryptingCredentials(key,
                Microsoft.IdentityModel.Tokens.SecurityAlgorithms.RsaOAEP, Microsoft.IdentityModel.Tokens.SecurityAlgorithms.Aes256CbcHmacSha512));
        });
        using var provider = builder.Services.BuildServiceProvider();
        Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IOptionsMonitor<ServerOptions>>().CurrentValue);
    }

    [Fact]
    public void Certificate_loading_failure_does_not_disclose_path_or_provider_exception()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Production });
        builder.Services.AddOpenIddictServer(o => o.SigningCertificateFiles.Add(new OpenIddictCertificateOptions
        { Path = "/nonexistent/PRIVATE_CERTIFICATE_PATH.pfx", Password = "PRIVATE_CERTIFICATE_PASSWORD" }));
        using var provider = builder.Services.BuildServiceProvider();
        var exception = Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<IOptionsMonitor<ServerOptions>>().CurrentValue);
        Assert.DoesNotContain("PRIVATE_", exception.ToString());
        Assert.Null(exception.InnerException);
    }

    [Fact]
    public void Platform_configuration_loads_real_external_certificates_and_issuer()
    {
        using var signingRsa = RSA.Create(2048);
        using var encryptionRsa = RSA.Create(2048);
        using var signing = new CertificateRequest("CN=sign-fixture", signingRsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(3));
        using var encryption = new CertificateRequest("CN=encrypt-fixture", encryptionRsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(3));
        var signPath = Path.GetTempFileName();
        var encryptPath = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(signPath, signing.Export(X509ContentType.Pfx, "fixture-only"));
            File.WriteAllBytes(encryptPath, encryption.Export(X509ContentType.Pfx, "fixture-only"));
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Production });
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["OpenIddict:Issuer"] = "https://platform.example.test/",
                ["OpenIddict:SigningCertificateFiles:0:Path"] = signPath,
                ["OpenIddict:SigningCertificateFiles:0:Password"] = "fixture-only",
                ["OpenIddict:EncryptionCertificateFiles:0:Path"] = encryptPath,
                ["OpenIddict:EncryptionCertificateFiles:0:Password"] = "fixture-only",
                ["OpenIddict:AccessTokenLifetimeMinutes"] = "17"
            });
            builder.AddCrestWeb();
            using var provider = builder.Services.BuildServiceProvider();
            var server = provider.GetRequiredService<IOptionsMonitor<ServerOptions>>().CurrentValue;
            Assert.Equal(new Uri("https://platform.example.test/"), server.Issuer);
            Assert.Equal(TimeSpan.FromMinutes(17), server.AccessTokenLifetime);
            Assert.Equal(signing.Thumbprint, Assert.IsType<Microsoft.IdentityModel.Tokens.X509SecurityKey>(Assert.Single(server.SigningCredentials).Key).Certificate.Thumbprint);
            Assert.Equal(encryption.Thumbprint, Assert.IsType<Microsoft.IdentityModel.Tokens.X509SecurityKey>(Assert.Single(server.EncryptionCredentials).Key).Certificate.Thumbprint);
        }
        finally
        {
            File.Delete(signPath);
            File.Delete(encryptPath);
        }
    }

    [Theory]
    [InlineData("Production", false, false)]
    [InlineData("Development", false, false)]
    [InlineData("Development", true, true)]
    public async Task Public_password_client_is_seeded_only_by_development_optin(string environment, bool enabled, bool created)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment });
        var applications = new Mock<IOpenIddictApplicationManager>();
        var scopes = new Mock<IOpenIddictScopeManager>();
        scopes.Setup(x => x.FindByNameAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(new object());
        OpenIddictApplicationDescriptor? descriptor = null;
        applications.Setup(x => x.CreateAsync(It.IsAny<OpenIddictApplicationDescriptor>(), It.IsAny<CancellationToken>()))
            .Callback<OpenIddictApplicationDescriptor, CancellationToken>((d, _) => descriptor = d).ReturnsAsync(new object());
        var seeder = new HostOpenIddictDataSeeder(applications.Object, scopes.Object, NullLogger<HostOpenIddictDataSeeder>.Instance,
            Options.Create(new OpenIddictServerOptions { EnableDevelopmentPublicPasswordClient = enabled }), builder.Environment);
        await seeder.SeedAsync();
        Assert.Equal(created, descriptor is not null);
        if (descriptor is not null)
        {
            Assert.Equal(ClientTypes.Public, descriptor.ClientType);
            Assert.Contains(Permissions.GrantTypes.Password, descriptor.Permissions);
            Assert.DoesNotContain(Permissions.GrantTypes.ClientCredentials, descriptor.Permissions);
        }
    }

    [Fact]
    public async Task Seeder_rejects_production_public_client_before_any_store_call()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Production });
        var applications = new Mock<IOpenIddictApplicationManager>(MockBehavior.Strict);
        var scopes = new Mock<IOpenIddictScopeManager>(MockBehavior.Strict);
        var seeder = new HostOpenIddictDataSeeder(applications.Object, scopes.Object, NullLogger<HostOpenIddictDataSeeder>.Instance,
            Options.Create(new OpenIddictServerOptions { EnableDevelopmentPublicPasswordClient = true }), builder.Environment);
        await Assert.ThrowsAsync<InvalidOperationException>(() => seeder.SeedAsync());
        applications.VerifyNoOtherCalls();
        scopes.VerifyNoOtherCalls();
    }

    [Fact]
    public void Production_without_explicit_keys_fails_closed()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Production });
        builder.Services.AddOpenIddictServer();
        using var provider = builder.Services.BuildServiceProvider();
        Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<IOptionsMonitor<ServerOptions>>().CurrentValue);
    }

    [Theory]
    [InlineData("EnableDevelopmentEphemeralKeys")]
    [InlineData("EnableDevelopmentPublicPasswordClient")]
    [InlineData("EnableDevelopmentHttpTransport")]
    [InlineData("EnableAuthorizationCodeFlow")]
    [InlineData("EnableClientCredentialsFlow")]
    [InlineData("EnablePasswordFlow")]
    [InlineData("EnableRefreshTokenFlow")]
    [InlineData("AccessTokenLifetimeMinutes")]
    [InlineData("RefreshTokenLifetimeDays")]
    public void Platform_rejects_explicit_whitespace_openiddict_values_when_options_are_resolved(string key)
    {
        foreach (var value in new[] { "", " ", "\t\r\n" })
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Development });
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                [$"OpenIddict:{key}"] = value
            });

            var register = () => builder.AddCrestWeb();
            register.Should().NotThrow("OpenIddict option validation remains deferred to options resolution");
            using var provider = builder.Services.BuildServiceProvider();

            var resolve = () => provider.GetRequiredService<IOptionsMonitor<ServerOptions>>().CurrentValue;
            resolve.Should().Throw<InvalidOperationException>()
                .WithMessage($"*Configuration key 'OpenIddict:{key}' contains an invalid value.*");
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PostConfigure_cannot_bypass_final_lifetime_validation(bool accessToken)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Development });
        builder.Services.AddOpenIddictServer(o => o.EnableDevelopmentEphemeralKeys = true);
        builder.Services.PostConfigure<ServerOptions>(o =>
        {
            if (accessToken) o.AccessTokenLifetime = TimeSpan.Zero;
            else o.RefreshTokenLifetime = TimeSpan.Zero;
        });
        using var provider = builder.Services.BuildServiceProvider();

        var exception = Assert.Throws<OptionsValidationException>(
            () => provider.GetRequiredService<IOptionsMonitor<ServerOptions>>().CurrentValue);

        exception.Failures.Should().Contain(failure => failure.Contains(
            accessToken ? "OpenIddict:AccessTokenLifetimeMinutes" : "OpenIddict:RefreshTokenLifetimeDays"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PostConfigure_lifetime_overflow_names_the_configuration_key(bool accessToken)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Development });
        builder.Services.AddOpenIddictServer(o => o.EnableDevelopmentEphemeralKeys = true);
        builder.Services.PostConfigure<ServerOptions>(o =>
        {
            if (accessToken) o.AccessTokenLifetime = TimeSpan.MaxValue;
            else o.RefreshTokenLifetime = TimeSpan.MaxValue;
        });
        using var provider = builder.Services.BuildServiceProvider();

        var exception = Assert.Throws<OptionsValidationException>(
            () => provider.GetRequiredService<IOptionsMonitor<ServerOptions>>().CurrentValue);

        exception.Failures.Should().Contain(failure => failure.Contains(
            accessToken ? "OpenIddict:AccessTokenLifetimeMinutes" : "OpenIddict:RefreshTokenLifetimeDays"));
        exception.Failures.Should().Contain(failure => failure.Contains("overflow"));
    }

    [Theory]
    [InlineData("https://issuer.example.test/#fragment")]
    [InlineData("https://issuer.example.test/?query=1")]
    [InlineData("http://issuer.example.test/")]
    public void PostConfigure_cannot_bypass_final_issuer_validation(string issuer)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Development });
        builder.Services.AddOpenIddictServer(o =>
        {
            o.EnableDevelopmentEphemeralKeys = true;
            o.Issuer = "https://issuer.example.test/";
        });
        builder.Services.PostConfigure<ServerOptions>(o => o.Issuer = new Uri(issuer));
        using var provider = builder.Services.BuildServiceProvider();

        var exception = Assert.Throws<OptionsValidationException>(
            () => provider.GetRequiredService<IOptionsMonitor<ServerOptions>>().CurrentValue);

        exception.Failures.Should().Contain(failure => failure.Contains("OpenIddict:Issuer"));
    }

    [Fact]
    public void Preflight_validates_final_transport_options_without_waiting_for_run()
    {
        using var rsa = RSA.Create(2048);
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Production });
        builder.Services.AddOpenIddictServer(o =>
        {
            o.SigningKeys.Add(new Microsoft.IdentityModel.Tokens.RsaSecurityKey(rsa));
            o.EncryptionKeys.Add(new Microsoft.IdentityModel.Tokens.RsaSecurityKey(rsa));
        });
        builder.Services.PostConfigure<global::OpenIddict.Server.AspNetCore.OpenIddictServerAspNetCoreOptions>(
            o => o.DisableTransportSecurityRequirement = true);
        using var provider = builder.Services.BuildServiceProvider();

        var exception = Assert.Throws<OptionsValidationException>(
            () => provider.ValidateOpenIddictServerConfiguration());

        exception.Failures.Should().Contain(failure => failure.Contains("OpenIddict:EnableDevelopmentHttpTransport"));
    }

    [Fact]
    public void Preflight_returns_the_final_server_options_when_configuration_is_valid()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Development });
        builder.Services.AddOpenIddictServer(o =>
        {
            o.EnableDevelopmentEphemeralKeys = true;
            o.Issuer = "https://preflight.example.test/";
        });
        using var provider = builder.Services.BuildServiceProvider();

        var server = provider.ValidateOpenIddictServerConfiguration();

        server.Issuer.Should().Be(new Uri("https://preflight.example.test/"));
        server.AccessTokenLifetime.Should().Be(TimeSpan.FromMinutes(60));
    }
}
