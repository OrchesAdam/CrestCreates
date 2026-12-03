using System;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.MultiTenancy.Abstract;
using CrestCreates.Security.Abstractions;
using CrestCreates.MultiTenancy;
using CrestCreates.Domain.Permission;
using CrestCreates.Domain.Repositories.Permission;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CrestCreates.Application.Tenants;

/// <summary>
/// Tenant bootstrap creates the tenant admin as a plain subject. Superadmin is a host-bootstrap
/// directory fact only; tenant admins reach permissions exclusively through explicit grants.
/// </summary>
public class TenantBootstrapper : ITenantDataSeedContributor
{
    private readonly IServiceProvider _serviceProvider;
    private readonly TenantBootstrapOptions _options;
    private readonly ILogger<TenantBootstrapper> _logger;

    public TenantBootstrapper(
        IServiceProvider serviceProvider,
        IOptions<TenantBootstrapOptions> options,
        ILogger<TenantBootstrapper> logger)
    {
        _serviceProvider = serviceProvider;
        _options = options.Value;
        _logger = logger;
    }

    public async Task<TenantSeedResult> SeedAsync(
        TenantInitializationContext context,
        CancellationToken cancellationToken = default)
    {
        if (!_options.EnableAutoBootstrap)
            return TenantSeedResult.Succeeded();

        try
        {
            using var scope = _serviceProvider.CreateScope();
            await BootstrapAdminUserAsync(scope, context, cancellationToken);
            await BootstrapDefaultRoleAsync(scope, context, cancellationToken);

            return TenantSeedResult.Succeeded();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return TenantSeedResult.Failed(ex.Message);
        }
    }

    private async Task BootstrapAdminUserAsync(IServiceScope scope, TenantInitializationContext context, CancellationToken cancellationToken)
    {
        var userRepository = scope.ServiceProvider.GetRequiredService<IUserRepository>();

        // Idempotent: skip if admin user already exists
        var existing = await userRepository.FindByUserNameAsync(
            _options.DefaultAdminUserName, context.TenantId.ToString(), cancellationToken);
        if (existing is not null)
            return;

        var passwordHasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
        var adminEmail = string.Format(_options.DefaultAdminEmail, context.TenantName.ToLowerInvariant());
        var hashedPassword = passwordHasher.HashPassword(_options.DefaultAdminPassword);
        var adminUser = new User(Guid.NewGuid(), _options.DefaultAdminUserName, adminEmail, context.TenantId.ToString())
        {
            IsActive = true,
            PasswordHash = hashedPassword
        };

        await userRepository.InsertAsync(adminUser, cancellationToken);
        _logger.LogDebug("租户 {TenantName} 创建管理员用户 {UserName}", context.TenantName, adminUser.UserName);
    }

    private async Task BootstrapDefaultRoleAsync(IServiceScope scope, TenantInitializationContext context, CancellationToken cancellationToken)
    {
        var roleRepository = scope.ServiceProvider.GetRequiredService<IRoleRepository>();

        // Idempotent: skip if default role already exists
        var existing = await roleRepository.FindByNameAsync(
            _options.DefaultRoleName, context.TenantId.ToString(), cancellationToken);
        if (existing is not null)
            return;

        var role = new Role(Guid.NewGuid(), _options.DefaultRoleName, context.TenantId.ToString())
        {
            DisplayName = _options.DefaultRoleDisplayName,
            IsActive = true
        };

        await roleRepository.InsertAsync(role, cancellationToken);
        _logger.LogDebug("租户 {TenantName} 创建默认角色 {RoleName}", context.TenantName, role.Name);
    }
}
