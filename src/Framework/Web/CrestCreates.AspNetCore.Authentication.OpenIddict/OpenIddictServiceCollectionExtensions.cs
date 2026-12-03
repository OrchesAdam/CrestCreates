using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;
using CrestCreates.AspNetCore.Authentication.OpenIddict.Handlers;
using CrestCreates.AspNetCore.Authentication.OpenIddict.Services;
using CrestCreates.Domain.OpenIddict;
using CrestCreates.Security.Abstractions;
using CrestCreates.OpenApi;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using OpenIddict.Validation.AspNetCore;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace CrestCreates.AspNetCore.Authentication.OpenIddict;

public static class OpenIddictServiceCollectionExtensions
{
    public static global::OpenIddict.Server.OpenIddictServerOptions ValidateOpenIddictServerConfiguration(
        this IServiceProvider services)
    {
        // Resolving the monitors runs every Configure/PostConfigure and all registered
        // validators on the FINAL options, so preflight covers transport, issuer and
        // lifetimes before any migration or seeding runs.
        var options = services.GetRequiredService<IOptionsMonitor<global::OpenIddict.Server.OpenIddictServerOptions>>()
            .CurrentValue;
        _ = services.GetRequiredService<IOptionsMonitor<global::OpenIddict.Server.AspNetCore.OpenIddictServerAspNetCoreOptions>>()
            .CurrentValue;
        _ = services.GetRequiredService<OpenIddictKeyMaterial>();
        return options;
    }

    public static IServiceCollection AddOpenIddictServer(
        this IServiceCollection services,
        Action<OpenIddictServerOptions>? configure = null)
    {
        if (configure is not null)
        {
            services.AddOptions<OpenIddictServerOptions>().Configure(configure);
        }
        if (services.Any(service => service.ServiceType == typeof(OpenIddictKeyMaterial)))
        {
            return services;
        }

        services.AddSingleton<OpenIddictKeyMaterial>();

        services.AddOpenIddict()
            .AddCore(coreOptions =>
            {
                coreOptions.UseEntityFrameworkCore()
                    .UseDbContext<OpenIddictDbContext>()
                    .ReplaceDefaultEntities<
                        OpenIddictApplication,
                        OpenIddictAuthorization,
                        OpenIddictScope,
                        OpenIddictToken,
                        long>();
            })
            .AddServer(serverOptions =>
            {
                serverOptions
                    .SetAuthorizationEndpointUris("/connect/authorize")
                    .SetTokenEndpointUris("/connect/token")
                    .SetUserInfoEndpointUris("/connect/userinfo");

                serverOptions.RegisterScopes(
                    Scopes.OpenId,
                    Scopes.Profile,
                    Scopes.Email,
                    Scopes.OfflineAccess);

                services.AddOptions<global::OpenIddict.Server.OpenIddictServerOptions>()
                    .Configure<OpenIddictKeyMaterial>((server, material) =>
                    {
                        var options = material.Options;
                        if (options.EnableAuthorizationCodeFlow)
                        {
                            server.GrantTypes.Add(GrantTypes.AuthorizationCode);
                            server.ResponseTypes.Add(ResponseTypes.Code);
                        }
                        if (options.EnableClientCredentialsFlow) server.GrantTypes.Add(GrantTypes.ClientCredentials);
                        if (options.EnablePasswordFlow) server.GrantTypes.Add(GrantTypes.Password);
                        if (options.EnableRefreshTokenFlow) server.GrantTypes.Add(GrantTypes.RefreshToken);
                        if (!string.IsNullOrWhiteSpace(options.Issuer))
                        {
                            if (!Uri.TryCreate(options.Issuer, UriKind.Absolute, out var issuer) ||
                                issuer.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(issuer.Query) || !string.IsNullOrEmpty(issuer.Fragment))
                                throw new InvalidOperationException("Configuration key 'OpenIddict:Issuer' must be an absolute HTTPS URI without query or fragment.");
                            server.Issuer = issuer;
                        }
                        server.AccessTokenLifetime = TimeSpan.FromMinutes(options.AccessTokenLifetimeMinutes);
                        server.RefreshTokenLifetime = TimeSpan.FromDays(options.RefreshTokenLifetimeDays);
                        foreach (var key in material.SigningKeys)
                            server.SigningCredentials.Add(new SigningCredentials(key, SecurityAlgorithms.RsaSha256));
                        foreach (var key in material.EncryptionKeys)
                            server.EncryptionCredentials.Add(new EncryptingCredentials(key, SecurityAlgorithms.RsaOAEP, SecurityAlgorithms.Aes256CbcHmacSha512));
                    })
                    // Validators run after every PostConfigure, including OpenIddict's credential sorting.
                    // Keep historical certificates for validation/decryption; only guard new issuance.
                    .Validate(server => IsSelectedCertificateValid(server.SigningCredentials.FirstOrDefault()?.Key, server.TimeProvider!),
                        "OpenIddict selected signing certificate is outside its validity period.")
                    .Validate(server => IsSelectedCertificateValid(server.EncryptionCredentials.FirstOrDefault()?.Key, server.TimeProvider!),
                        "OpenIddict selected encryption certificate is outside its validity period.")
                    // Final-value guards: PostConfigure must not bypass issuer or lifetime semantics.
                    .Validate(server => server.Issuer is null ||
                            (server.Issuer.IsAbsoluteUri && server.Issuer.Scheme == Uri.UriSchemeHttps &&
                             string.IsNullOrEmpty(server.Issuer.Query) && string.IsNullOrEmpty(server.Issuer.Fragment)),
                        "Configuration key 'OpenIddict:Issuer' must be an absolute HTTPS URI without query or fragment.")
                    // The expiry (now + lifetime) must stay representable as DateTimeOffset; an
                    // int-scale cap on TotalDays would still admit DateTimeOffset overflow.
                    .Validate(server => server.AccessTokenLifetime is null ||
                            (server.AccessTokenLifetime > TimeSpan.Zero &&
                             server.AccessTokenLifetime <= DateTimeOffset.MaxValue - server.TimeProvider!.GetUtcNow()),
                        "Configuration key 'OpenIddict:AccessTokenLifetimeMinutes' must be positive and must not overflow the supported lifetime range.")
                    .Validate(server => server.RefreshTokenLifetime is null ||
                            (server.RefreshTokenLifetime > TimeSpan.Zero &&
                             server.RefreshTokenLifetime <= DateTimeOffset.MaxValue - server.TimeProvider!.GetUtcNow()),
                        "Configuration key 'OpenIddict:RefreshTokenLifetimeDays' must be positive and must not overflow the supported lifetime range.")
                    .ValidateOnStart();

                serverOptions.DisableAccessTokenEncryption();

                serverOptions.UseAspNetCore()
                    .EnableAuthorizationEndpointPassthrough()
                    .EnableTokenEndpointPassthrough()
                    .EnableUserInfoEndpointPassthrough();

            })
            .AddValidation(validationOptions =>
            {
                validationOptions.UseAspNetCore();
                validationOptions.UseLocalServer();
            });

        services.AddOptions<global::OpenIddict.Server.AspNetCore.OpenIddictServerAspNetCoreOptions>()
            .Configure<OpenIddictKeyMaterial>((server, material) =>
            {
                server.DisableTransportSecurityRequirement = material.Options.EnableDevelopmentHttpTransport;
            })
            .Validate<IHostEnvironment>(
                (server, environment) => environment.IsDevelopment() || !server.DisableTransportSecurityRequirement,
                "Configuration key 'OpenIddict:EnableDevelopmentHttpTransport' may only disable HTTPS transport security in the Development environment.")
            .ValidateOnStart();

        services.AddHttpContextAccessor();
        services.TryAddScoped<IIdentitySecurityLogWriter, IdentitySecurityLogServiceImpl>();
        services.TryAddScoped<IPasswordGrantHandler, PasswordGrantHandlerImpl>();
        services.TryAddScoped<IRefreshTokenGrantHandler, RefreshTokenGrantHandlerImpl>();

        // Register source-generated JSON metadata for OpenIddict DTOs
        // so that OpenAPI schema generation works in AoT/trimming mode.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IOpenApiJsonTypeInfoContributor, OpenIddictJsonTypeInfoContributor>());

        // Register host OpenIddict data seeder (scopes + client application)
        services.TryAddEnumerable(ServiceDescriptor.Scoped<CrestCreates.MultiTenancy.Abstract.IDataSeeder, HostOpenIddictDataSeeder>());

        return services;
    }

    private static bool IsSelectedCertificateValid(SecurityKey? key, TimeProvider timeProvider)
    {
        if (key is not X509SecurityKey certificate) return true;
        var now = timeProvider.GetUtcNow().UtcDateTime;
        return certificate.Certificate.NotBefore.ToUniversalTime() <= now &&
            certificate.Certificate.NotAfter.ToUniversalTime() >= now;
    }

    public static AuthenticationBuilder AddOpenIddictAuthentication(
        this IServiceCollection services)
    {
        return services.AddAuthentication(options =>
        {
            options.DefaultScheme = OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme;
        });
    }
}

internal sealed class OpenIddictKeyMaterial : IDisposable
{
    private readonly List<X509Certificate2> _ownedCertificates = new();
    private readonly List<RSA> _ownedRsa = new();
    public List<SecurityKey> SigningKeys { get; } = new();
    public List<SecurityKey> EncryptionKeys { get; } = new();

    public OpenIddictServerOptions Options { get; }

    public OpenIddictKeyMaterial(IOptions<OpenIddictServerOptions> options, IHostEnvironment environment)
    {
        Options = options.Value;
        if ((Options.EnableDevelopmentEphemeralKeys || Options.EnableDevelopmentPublicPasswordClient || Options.EnableDevelopmentHttpTransport) && !environment.IsDevelopment())
            throw new InvalidOperationException("Configuration keys 'OpenIddict:EnableDevelopmentEphemeralKeys', 'OpenIddict:EnableDevelopmentPublicPasswordClient' and 'OpenIddict:EnableDevelopmentHttpTransport' require the Development host environment.");
        if (Options.EnableDevelopmentPublicPasswordClient && !Options.EnablePasswordFlow)
            throw new InvalidOperationException("Configuration key 'OpenIddict:EnableDevelopmentPublicPasswordClient' requires 'OpenIddict:EnablePasswordFlow'.");
        try
        {
            SigningKeys.AddRange(Options.SigningKeys);
            EncryptionKeys.AddRange(Options.EncryptionKeys);
            SigningKeys.AddRange(Options.SigningCertificates.Select(c => new X509SecurityKey(c)));
            EncryptionKeys.AddRange(Options.EncryptionCertificates.Select(c => new X509SecurityKey(c)));
            Load(Options.SigningCertificateFiles, SigningKeys, "OpenIddict:SigningCertificateFiles");
            Load(Options.EncryptionCertificateFiles, EncryptionKeys, "OpenIddict:EncryptionCertificateFiles");
            if (Options.EnableDevelopmentEphemeralKeys)
            {
                if (SigningKeys.Count == 0) SigningKeys.Add(Ephemeral());
                if (EncryptionKeys.Count == 0) EncryptionKeys.Add(Ephemeral());
            }
            if (SigningKeys.Count == 0 || EncryptionKeys.Count == 0)
                throw new InvalidOperationException("OpenIddict requires configured signing and encryption keys ('OpenIddict:SigningCertificateFiles' / 'OpenIddict:EncryptionCertificateFiles'); development ephemeral keys require explicit 'OpenIddict:EnableDevelopmentEphemeralKeys' opt-in.");
            ValidateCertificateUsage(SigningKeys, X509KeyUsageFlags.DigitalSignature, "OpenIddict:SigningCertificateFiles");
            ValidateCertificateUsage(EncryptionKeys, X509KeyUsageFlags.KeyEncipherment, "OpenIddict:EncryptionCertificateFiles");
            foreach (var key in SigningKeys.Concat(EncryptionKeys))
            {
                if (key.KeySize < 2048 || !key.IsSupportedAlgorithm(SecurityAlgorithms.RsaSha256) ||
                    !key.IsSupportedAlgorithm(SecurityAlgorithms.RsaOAEP) ||
                    (key is RsaSecurityKey rsa && rsa.PrivateKeyStatus != PrivateKeyStatus.Exists) ||
                    (key is X509SecurityKey certificate && !certificate.Certificate.HasPrivateKey))
                    throw new InvalidOperationException("OpenIddict requires RSA private keys of at least 2048 bits for signing and encryption ('OpenIddict:SigningCertificateFiles' / 'OpenIddict:EncryptionCertificateFiles').");
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private static void ValidateCertificateUsage(IEnumerable<SecurityKey> keys, X509KeyUsageFlags requiredUsage, string configurationKey)
    {
        foreach (var certificate in keys.OfType<X509SecurityKey>().Select(k => k.Certificate))
        {
            var usages = certificate.Extensions.OfType<X509KeyUsageExtension>().ToArray();
            if (certificate.Version >= 3 && usages.Length != 0 && !usages.Any(u => u.KeyUsages.HasFlag(requiredUsage)))
                throw new InvalidOperationException($"OpenIddict certificate key usage does not permit its configured purpose (configuration key '{configurationKey}').");
        }
    }

    private SecurityKey Ephemeral()
    {
        var rsa = RSA.Create(2048);
        _ownedRsa.Add(rsa);
        return new RsaSecurityKey(rsa) { KeyId = Guid.NewGuid().ToString("N") };
    }

    private void Load(
        IEnumerable<OpenIddictCertificateOptions> files,
        List<SecurityKey> keys,
        string configurationKey)
    {
        var index = 0;
        foreach (var file in files)
        {
            X509Certificate2 certificate;
            try
            {
                certificate = X509CertificateLoader.LoadPkcs12FromFile(file.Path, file.Password, X509KeyStorageFlags.EphemeralKeySet);
            }
            catch (Exception exception) when (exception is CryptographicException or System.IO.IOException or UnauthorizedAccessException or ArgumentException)
            {
                throw new InvalidOperationException(
                    $"Configuration key '{configurationKey}[{index}]' could not be loaded.");
            }
            _ownedCertificates.Add(certificate);
            keys.Add(new X509SecurityKey(certificate));
            index++;
        }
    }

    public void Dispose()
    {
        foreach (var certificate in _ownedCertificates) certificate.Dispose();
        foreach (var rsa in _ownedRsa) rsa.Dispose();
    }
}
