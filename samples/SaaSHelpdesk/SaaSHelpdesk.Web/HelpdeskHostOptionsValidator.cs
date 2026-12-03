using System.Security.Cryptography.X509Certificates;
using CrestCreates.Security.Abstractions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Npgsql;
using SaaSHelpdesk.Domain.Shared.Permissions;

namespace SaaSHelpdesk.Web;

public sealed class HelpdeskHostOptionsValidator : IValidateOptions<HelpdeskHostOptions>
{
    private readonly IHostEnvironment _environment;
    private readonly IPasswordPolicyValidator _passwordPolicyValidator;

    public HelpdeskHostOptionsValidator(
        IHostEnvironment environment,
        IPasswordPolicyValidator passwordPolicyValidator)
    {
        _environment = environment;
        _passwordPolicyValidator = passwordPolicyValidator;
    }

    public ValidateOptionsResult Validate(string? name, HelpdeskHostOptions options)
    {
        var failures = new List<string>();
        ValidateConnectionString(options.ConnectionString, failures);
        ValidateSeedIdentity(options, failures);
        ValidateOpenIddict(options, failures);
        return failures.Count == 0
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(failures);
    }

    private static void ValidateConnectionString(string? connectionString, List<string> failures)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            failures.Add("ConnectionStrings:Default is required.");
            return;
        }

        try
        {
            var builder = new NpgsqlConnectionStringBuilder(connectionString);
            if (string.IsNullOrWhiteSpace(builder.Host) || string.IsNullOrWhiteSpace(builder.Database))
            {
                failures.Add("ConnectionStrings:Default must specify Host and Database.");
            }
            else
            {
                SaaSHelpdesk.EntityFrameworkCore.DatabaseTargetKey.RequireExplicitSchema(builder);
            }
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or InvalidOperationException)
        {
            failures.Add("ConnectionStrings:Default is invalid or must explicitly configure exactly one PostgreSQL schema in SearchPath.");
        }
    }

    private void ValidateSeedIdentity(HelpdeskHostOptions options, List<string> failures)
    {
        Require(options.SeedIdentity.TenantId, "SeedIdentity:TenantId", failures);
        RequireMaxLength(options.SeedIdentity.TenantId, 64, "SeedIdentity:TenantId", failures);
        Require(options.SeedIdentity.RoleName, "SeedIdentity:RoleName", failures);
        RequireMaxLength(options.SeedIdentity.RoleName, 64, "SeedIdentity:RoleName", failures);
        if (string.Equals(options.SeedIdentity.RoleName, HelpdeskPermissions.CustomerPortal.ApiKeyRoleName, StringComparison.OrdinalIgnoreCase))
        {
            failures.Add("SeedIdentity:RoleName cannot use the reserved customer portal principal role.");
        }
        Require(options.SeedIdentity.UserName, "SeedIdentity:UserName", failures);
        RequireMaxLength(options.SeedIdentity.UserName, 64, "SeedIdentity:UserName", failures);
        Require(options.SeedIdentity.Email, "SeedIdentity:Email", failures);
        RequireMaxLength(options.SeedIdentity.Email, 256, "SeedIdentity:Email", failures);
        Require(options.SeedIdentity.Password, "SeedIdentity:Password", failures);

        if (!string.IsNullOrWhiteSpace(options.SeedIdentity.Email) &&
            (!options.SeedIdentity.Email.Contains('@', StringComparison.Ordinal) ||
             options.SeedIdentity.Email.StartsWith('@') || options.SeedIdentity.Email.EndsWith('@')))
        {
            failures.Add("SeedIdentity:Email must be a valid email address.");
        }

        if (string.IsNullOrEmpty(options.SeedIdentity.Password))
        {
            return;
        }

        if (!string.Equals(options.SeedIdentity.Password, options.SeedIdentity.Password.Trim(), StringComparison.Ordinal))
        {
            failures.Add("SeedIdentity:Password must not contain leading or trailing whitespace.");
        }

        if (!IsProductionPasswordAcceptable(options.SeedIdentity.Password))
        {
            failures.Add("SeedIdentity:Password must be replaced with a deployment-provided secret in non-development environments.");
        }

        try
        {
            _passwordPolicyValidator.Validate(options.SeedIdentity.Password);
        }
        catch (ArgumentException)
        {
            failures.Add("SeedIdentity:Password does not satisfy the configured Identity password policy.");
        }
    }

    private bool IsProductionPasswordAcceptable(string password) =>
        _environment.IsDevelopment() || !HelpdeskSampleCredentials.IsPublicBootstrapPassword(password);

    private void ValidateOpenIddict(HelpdeskHostOptions hostOptions, List<string> failures)
    {
        var options = hostOptions.OpenIddict;
        Require(options.Issuer, "OpenIddict:Issuer", failures);
        if (!string.IsNullOrWhiteSpace(options.Issuer) &&
            (!Uri.TryCreate(options.Issuer, UriKind.Absolute, out var issuer) ||
             issuer.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(issuer.Query) || !string.IsNullOrEmpty(issuer.Fragment)))
        {
            failures.Add("OpenIddict:Issuer must be an absolute HTTPS URI without query or fragment.");
        }

        if (options.AccessTokenLifetimeMinutes <= 0)
        {
            failures.Add("OpenIddict:AccessTokenLifetimeMinutes must be positive.");
        }

        if (options.RefreshTokenLifetimeDays <= 0)
        {
            failures.Add("OpenIddict:RefreshTokenLifetimeDays must be positive.");
        }

        if (options.EnableDevelopmentEphemeralKeys && !_environment.IsDevelopment())
        {
            failures.Add("OpenIddict:EnableDevelopmentEphemeralKeys requires the Development environment.");
        }

        if (options.EnableDevelopmentPublicPasswordClient && !options.EnablePasswordFlow)
        {
            failures.Add("OpenIddict:EnableDevelopmentPublicPasswordClient requires OpenIddict:EnablePasswordFlow.");
        }

        if (!options.EnableDevelopmentEphemeralKeys)
        {
            if (!options.SigningCertificateFiles.Any(certificate => !string.IsNullOrWhiteSpace(certificate.Path)))
            {
                failures.Add("OpenIddict:SigningCertificateFiles is required unless OpenIddict:EnableDevelopmentEphemeralKeys is enabled.");
            }

            if (!options.EncryptionCertificateFiles.Any(certificate => !string.IsNullOrWhiteSpace(certificate.Path)))
            {
                failures.Add("OpenIddict:EncryptionCertificateFiles is required unless OpenIddict:EnableDevelopmentEphemeralKeys is enabled.");
            }

            ValidateCertificates(options.SigningCertificateFiles, "OpenIddict:SigningCertificateFiles", failures);
            ValidateCertificates(options.EncryptionCertificateFiles, "OpenIddict:EncryptionCertificateFiles", failures);
        }
    }

    private static void ValidateCertificates(
        IReadOnlyList<HelpdeskOpenIddictCertificateOptions> certificates,
        string configurationKey,
        List<string> failures)
    {
        for (var index = 0; index < certificates.Count; index++)
        {
            var certificate = certificates[index];
            if (string.IsNullOrWhiteSpace(certificate.Path))
            {
                failures.Add($"{configurationKey}[{index}]:Path is required.");
                continue;
            }

            try
            {
                using var loaded = X509CertificateLoader.LoadPkcs12FromFile(
                    certificate.Path, certificate.Password, X509KeyStorageFlags.EphemeralKeySet);
            }
            catch (Exception exception) when (exception is System.Security.Cryptography.CryptographicException
                                                 or System.IO.IOException
                                                 or UnauthorizedAccessException
                                                 or ArgumentException)
            {
                failures.Add($"{configurationKey}[{index}] could not be loaded.");
            }
        }
    }

    private static void RequireMaxLength(string? value, int maximumLength, string key, List<string> failures)
    {
        if (value is { Length: > 0 } && value.Length > maximumLength)
        {
            failures.Add($"{key} must not exceed {maximumLength} characters.");
        }
    }

    private static void Require(string? value, string key, List<string> failures)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            failures.Add($"{key} is required.");
        }
    }
}
