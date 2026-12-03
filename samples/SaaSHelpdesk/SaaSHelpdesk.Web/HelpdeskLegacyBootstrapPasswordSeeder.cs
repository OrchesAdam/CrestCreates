using CrestCreates.Data.EFCore.DataSeed;
using CrestCreates.Domain.Settings;
using CrestCreates.Domain.Shared.Settings;
using CrestCreates.MultiTenancy.Abstract;
using CrestCreates.Security.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using SaaSHelpdesk.EntityFrameworkCore;

namespace SaaSHelpdesk.Web;

/// <summary>
/// Databases seeded by earlier releases carry the bundled public bootstrap password and no
/// password-origin record, so the framework seeder cannot prove ownership and leaves the hash
/// untouched. This seeder rotates a provably public legacy hash to the configured deployment
/// password; an operator-chosen hash matches no public candidate and stays untouched.
/// </summary>
public sealed class HelpdeskLegacyBootstrapPasswordSeeder : IDataSeeder
{
    private const string PasswordConfigurationKey = "SeedIdentity:Password";

    private readonly HelpdeskDbContext _dbContext;
    private readonly IPasswordHasher _passwordHasher;
    private readonly IConfiguration _configuration;
    private readonly ILogger<HelpdeskLegacyBootstrapPasswordSeeder> _logger;

    public HelpdeskLegacyBootstrapPasswordSeeder(
        HelpdeskDbContext dbContext,
        IPasswordHasher passwordHasher,
        IConfiguration configuration,
        ILogger<HelpdeskLegacyBootstrapPasswordSeeder> logger)
    {
        _dbContext = dbContext;
        _passwordHasher = passwordHasher;
        _configuration = configuration;
        _logger = logger;
    }

    public async Task SeedAsync(CancellationToken cancellationToken = default)
    {
        var tenantName = _configuration["SeedIdentity:TenantId"] ?? "host";
        var userName = _configuration["SeedIdentity:UserName"] ?? "admin";
        var tenant = await _dbContext.Tenants.SingleOrDefaultAsync(
            entry => entry.Name == tenantName, cancellationToken);
        if (tenant is null)
        {
            return;
        }

        var user = await _dbContext.Users.FirstOrDefaultAsync(
            entry => entry.UserName == userName && entry.TenantId == tenant.Id.ToString(), cancellationToken);
        if (user?.PasswordHash is not { Length: > 0 } storedHash)
        {
            return;
        }

        var originName = HostIdentityDataSeeder.PasswordOriginSettingPrefix + tenant.Id + "|" + userName;
        if (await _dbContext.SettingValues.AnyAsync(
                setting => setting.Name == originName && setting.Scope == SettingScope.Global,
                cancellationToken))
        {
            return;
        }

        var password = _configuration[PasswordConfigurationKey];
        if (string.IsNullOrWhiteSpace(password))
        {
            return;
        }

        var isLegacyPublicHash = HelpdeskSampleCredentials.PublicBootstrapPasswordCandidates
            .Any(candidate => _passwordHasher.VerifyPassword(storedHash, candidate));
        if (!isLegacyPublicHash)
        {
            return;
        }

        var rotatedHash = _passwordHasher.HashPassword(password);
        user.PasswordHash = rotatedHash;
        user.LastPasswordChangeTime = DateTime.UtcNow;
        _dbContext.SettingValues.Add(new SettingValue(
            Guid.NewGuid(), originName, SettingScope.Global, string.Empty, rotatedHash, false));
        await _dbContext.SaveChangesAsync(cancellationToken);
        _logger.LogWarning(
            "Replaced a legacy public bootstrap password for {UserName}; the configured {ConfigurationKey} now applies.",
            userName,
            PasswordConfigurationKey);
    }
}
