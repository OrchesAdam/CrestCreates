using CrestCreates.AspNetCore.Authentication.OpenIddict;
using CrestCreates.Infrastructure.Authorization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace SaaSHelpdesk.Web;

public sealed class HelpdeskStartupValidationService(
    IOptionsMonitor<IdentityAuthenticationOptions> identityOptionsMonitor,
    IServiceProvider services)
{
    public void Validate()
    {
        // Resolving the host options also resolves the password policy, which consumes identity options.
        _ = identityOptionsMonitor.CurrentValue;
        var options = services.GetRequiredService<IOptionsMonitor<HelpdeskHostOptions>>().CurrentValue;
        EnsureExecutionConfigurationMatches(options, services.GetRequiredService<IConfiguration>());

        var serverOptions = services.ValidateOpenIddictServerConfiguration();
        var configuredIssuer = Uri.TryCreate(options.OpenIddict.Issuer, UriKind.Absolute, out var issuer) ? issuer : null;
        // AbsoluteUri comparison keeps fragments significant; Uri.Equals would ignore them.
        if (configuredIssuer is null || serverOptions.Issuer is null ||
            !string.Equals(configuredIssuer.AbsoluteUri, serverOptions.Issuer.AbsoluteUri, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "Configuration key 'OpenIddict:Issuer' does not match the effective OpenIddict server issuer.");
        }
    }

    // The DbContext factory and the framework seeders read IConfiguration directly. A PostConfigure
    // override of the effective host options must not validate one value while execution uses
    // another, so divergence fails the preflight instead of silently migrating the wrong database
    // or seeding a different password than the one that was validated.
    private static void EnsureExecutionConfigurationMatches(HelpdeskHostOptions options, IConfiguration configuration)
    {
        RequireSame("ConnectionStrings:Default", configuration.GetConnectionString("Default"), options.ConnectionString);
        var seedIdentity = options.SeedIdentity;
        RequireSame("SeedIdentity:TenantId", configuration["SeedIdentity:TenantId"], seedIdentity.TenantId);
        RequireSame("SeedIdentity:RoleName", configuration["SeedIdentity:RoleName"], seedIdentity.RoleName);
        RequireSame("SeedIdentity:UserName", configuration["SeedIdentity:UserName"], seedIdentity.UserName);
        RequireSame("SeedIdentity:Email", configuration["SeedIdentity:Email"], seedIdentity.Email);
        RequireSame("SeedIdentity:Password", configuration["SeedIdentity:Password"], seedIdentity.Password);
    }

    private static void RequireSame(string key, string? configured, string? effective)
    {
        if (!string.Equals(configured ?? string.Empty, effective ?? string.Empty, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Configuration key '{key}' was changed after binding; startup execution reads the configured value.");
        }
    }
}
