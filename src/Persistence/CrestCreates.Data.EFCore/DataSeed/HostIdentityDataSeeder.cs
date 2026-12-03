using System;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Security.Abstractions;
using CrestCreates.Domain.Permission;
using CrestCreates.Domain.Settings;
using CrestCreates.Domain.Shared.Settings;
using CrestCreates.MultiTenancy.Abstract;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace CrestCreates.Data.EFCore.DataSeed;

/// <summary>
/// Seeds host-level identity data at application startup.
/// Creates the host tenant, admin role, admin user, and user-role link.
/// All operations are idempotent — safe to run on every startup.
/// </summary>
public class HostIdentityDataSeeder : IDataSeeder
{
    public const string PasswordOriginSettingPrefix = "CrestCreates.DataSeed.HostIdentity.PasswordOrigin|";

    private const string PasswordConfigurationKey = "SeedIdentity:Password";

    private readonly DbContext _dbContext;
    private readonly IPasswordHasher _passwordHasher;
    private readonly IPasswordPolicyValidator _passwordPolicyValidator;
    private readonly IConfiguration _configuration;
    private readonly ILogger<HostIdentityDataSeeder> _logger;

    public HostIdentityDataSeeder(
        DbContext dbContext,
        IPasswordHasher passwordHasher,
        IPasswordPolicyValidator passwordPolicyValidator,
        IConfiguration configuration,
        ILogger<HostIdentityDataSeeder> logger)
    {
        _dbContext = dbContext;
        _passwordHasher = passwordHasher;
        _passwordPolicyValidator = passwordPolicyValidator;
        _configuration = configuration;
        _logger = logger;
    }

    public async Task SeedAsync(CancellationToken cancellationToken = default)
    {
        var tenantName = _configuration["SeedIdentity:TenantId"] ?? "host";
        var roleName = _configuration["SeedIdentity:RoleName"] ?? "Administrators";
        var userName = _configuration["SeedIdentity:UserName"] ?? "admin";
        var email = _configuration["SeedIdentity:Email"] ?? "admin@localhost.local";
        var password = _configuration[PasswordConfigurationKey];
        var defaultConnectionString = _configuration.GetConnectionString("Default");

        _logger.LogInformation("Seeding host identity: Tenant={TenantId}, Role={RoleName}, User={UserName}",
            tenantName, roleName, userName);

        var tenant = await _dbContext.Set<Tenant>()
            .FirstOrDefaultAsync(t => t.Name == tenantName, cancellationToken);
        var existingUser = tenant is null ? null : await _dbContext.Set<User>()
            .FirstOrDefaultAsync(u => u.UserName == userName && u.TenantId == tenant.Id.ToString(), cancellationToken);
        var passwordOrigin = tenant is null ? null : await _dbContext.Set<SettingValue>()
            .FirstOrDefaultAsync(setting =>
                    setting.Name == PasswordOriginSettingPrefix + tenant.Id + "|" + userName &&
                    setting.Scope == SettingScope.Global,
                cancellationToken);

        // Only a hash previously written by the seeder can be rotated. A legacy hash can
        // be adopted after proving it matches the configured password.
        var seederOwnsPassword = passwordOrigin is not null && existingUser is not null &&
            existingUser.PasswordHash == passwordOrigin.Value;
        var matchesConfiguredPassword = (passwordOrigin is null || seederOwnsPassword) &&
            existingUser?.PasswordHash is { Length: > 0 } storedHash && !string.IsNullOrWhiteSpace(password) &&
            _passwordHasher.VerifyPassword(storedHash, password);

        // Validate and hash before tracking or saving any seed changes.
        var seededHash = existingUser is null || (seederOwnsPassword && password is not null && !matchesConfiguredPassword)
            ? HashSeedPassword(password)
            : null;

        // Seed host tenant
        if (tenant == null)
        {
            tenant = new Tenant(Guid.NewGuid(), tenantName)
            {
                DisplayName = _configuration["SeedIdentity:TenantId"] ?? tenantName,
                IsActive = true,
                CreationTime = DateTime.UtcNow
            };
            _dbContext.Set<Tenant>().Add(tenant);
            _logger.LogInformation("Created host tenant: {TenantId}", tenantName);
        }
        else
        {
            tenant.DisplayName ??= _configuration["SeedIdentity:TenantId"] ?? tenantName;
        }

        // Seed default connection string for host tenant
        if (!string.IsNullOrWhiteSpace(defaultConnectionString))
        {
            var existingConnStr = await _dbContext.Set<TenantConnectionString>()
                .FirstOrDefaultAsync(cs =>
                    cs.TenantId == tenant.Id &&
                    cs.Name == TenantConnectionString.DefaultName, cancellationToken);
            if (existingConnStr == null)
            {
                _dbContext.Set<TenantConnectionString>().Add(
                    new TenantConnectionString(
                        Guid.NewGuid(),
                        tenant.Id,
                        TenantConnectionString.DefaultName,
                        defaultConnectionString));
            }
            else
            {
                existingConnStr.SetValue(defaultConnectionString);
            }
        }

        // Seed admin role
        var role = await _dbContext.Set<Role>()
            .FirstOrDefaultAsync(r => r.Name == roleName && r.TenantId == tenant.Id.ToString(), cancellationToken);
        if (role == null)
        {
            role = new Role(Guid.NewGuid(), roleName, tenant.Id.ToString())
            {
                DisplayName = roleName,
                IsActive = true,
                CreationTime = DateTime.UtcNow
            };
            _dbContext.Set<Role>().Add(role);
            _logger.LogInformation("Created role: {RoleName}", roleName);
        }

        // Seed admin user
        if (existingUser is null)
        {
            existingUser = new User(Guid.NewGuid(), userName, email, tenant.Id.ToString())
            {
                PasswordHash = seededHash,
                IsActive = true,
                IsSuperAdmin = true,
                LockoutEnabled = true,
                CreationTime = DateTime.UtcNow,
                LastPasswordChangeTime = DateTime.UtcNow
            };
            _dbContext.Set<User>().Add(existingUser);
            _logger.LogInformation("Created host admin user: {UserName}", userName);
        }
        else if (seededHash is not null)
        {
            existingUser.PasswordHash = seededHash;
            existingUser.LastPasswordChangeTime = DateTime.UtcNow;
            _logger.LogInformation("Rotated the host admin password from SeedIdentity:Password for {UserName}", userName);
        }

        if (seededHash is not null && passwordOrigin is not null)
        {
            passwordOrigin.SetValue(seededHash, false);
        }
        else if (passwordOrigin is null && (seededHash is not null || matchesConfiguredPassword))
        {
            _dbContext.Set<SettingValue>().Add(new SettingValue(
                Guid.NewGuid(), PasswordOriginSettingPrefix + tenant.Id + "|" + userName, SettingScope.Global,
                string.Empty, existingUser.PasswordHash, false));
        }

        // Seed user-role link
        var userRole = await _dbContext.Set<UserRole>()
            .FirstOrDefaultAsync(ur => ur.UserId == existingUser.Id && ur.RoleId == role.Id, cancellationToken);
        if (userRole == null)
        {
            _dbContext.Set<UserRole>().Add(new UserRole(Guid.NewGuid(), existingUser.Id, role.Id, tenant.Id.ToString()));
            _logger.LogInformation("Linked user {UserName} to role {RoleName}", userName, roleName);
        }

        await _dbContext.SaveChangesAsync(cancellationToken);
        _logger.LogInformation("Host identity seeding completed.");
    }

    private string HashSeedPassword(string? password)
    {
        if (string.IsNullOrWhiteSpace(password))
        {
            throw new InvalidOperationException($"Configuration key '{PasswordConfigurationKey}' is required to seed the host admin password.");
        }

        string hash;
        try
        {
            _passwordPolicyValidator.Validate(password);
            hash = _passwordHasher.HashPassword(password);
        }
        catch (ArgumentException)
        {
            throw new InvalidOperationException($"Configuration key '{PasswordConfigurationKey}' must supply a valid identity password.");
        }

        if (string.IsNullOrWhiteSpace(hash))
        {
            throw new InvalidOperationException($"Configuration key '{PasswordConfigurationKey}' did not produce a password hash.");
        }

        return hash;
    }
}
