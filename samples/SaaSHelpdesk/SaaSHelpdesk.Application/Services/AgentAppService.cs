using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Application.Contracts.DTOs.Identity;
using CrestCreates.Application.Contracts.Interfaces;
using CrestCreates.Aop.Abstractions;
using CrestCreates.Aop.Interceptors;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.Domain.Repositories;
using CrestCreates.Domain.Repositories.Permission;
using CrestCreates.Domain.Shared.Attributes;
using CrestCreates.MultiTenancy.Abstract;
using SaaSHelpdesk.Application.Contracts.DTOs;
using SaaSHelpdesk.Application.Contracts.Interfaces;
using SaaSHelpdesk.Domain.Shared.Permissions;
using IdentityUserDto = SaaSHelpdesk.Application.Contracts.DTOs.IdentityUserDto;

namespace SaaSHelpdesk.Application.Services;

[CrestService]
[CapabilityCompatibilityProjection(
    ContractType = typeof(IAgentAppService),
    RegistrationMode = HttpProjectionRegistrationMode.ExplicitHost,
    RoutePrefix = "api/agent",
    CapabilityIdPrefix = "compat.appservice.agent")]
public class AgentAppService : IAgentAppService, IServiceProviderAccessor
{
    private readonly IUserAppService _userAppService;
    private readonly ICrestRepositoryBase<CrestCreates.Domain.Permission.Role, Guid> _roleRepository;
    private readonly IUserRoleRepository _userRoleRepository;
    private readonly ICrestRepositoryBase<CrestCreates.Domain.Permission.User, Guid> _userRepository;
    private readonly ICurrentTenant _currentTenant;
    private readonly IPermissionChecker _permissionChecker;

    public AgentAppService(
        IUserAppService userAppService,
        ICrestRepositoryBase<CrestCreates.Domain.Permission.Role, Guid> roleRepository,
        IUserRoleRepository userRoleRepository,
        ICrestRepositoryBase<CrestCreates.Domain.Permission.User, Guid> userRepository,
        ICurrentTenant currentTenant,
        IPermissionChecker permissionChecker,
        IServiceProvider serviceProvider)
    {
        _userAppService = userAppService;
        _roleRepository = roleRepository;
        _userRoleRepository = userRoleRepository;
        _userRepository = userRepository;
        _currentTenant = currentTenant;
        _permissionChecker = permissionChecker;
        ServiceProvider = serviceProvider ?? throw new ArgumentNullException(nameof(serviceProvider));
    }

    /// <summary>Intercept contract for the woven <c>[UnitOfWorkMo]</c> members below.</summary>
    public IServiceProvider ServiceProvider { get; }

    [UnitOfWorkMo]
    public async Task<IdentityUserDto> CreateAsync(CreateAgentDto input, CancellationToken cancellationToken = default)
    {
        await _permissionChecker.CheckAsync(HelpdeskPermissions.Agents.Create);
        if (!string.IsNullOrWhiteSpace(input.Role) &&
            string.Equals(input.Role, HelpdeskPermissions.CustomerPortal.ApiKeyRoleName, StringComparison.OrdinalIgnoreCase))
        {
            throw new UnauthorizedAccessException("The customer portal principal role cannot be assigned to an agent.");
        }

        var user = await _userAppService.CreateAsync(new CreateIdentityUserDto
        {
            UserName = input.UserName,
            Email = input.Email,
            Password = input.Password,
            TenantId = _currentTenant.Id ?? throw new InvalidOperationException("Agent creation requires a tenant context."),
        }, cancellationToken);

        if (!string.IsNullOrWhiteSpace(input.Role))
        {
            await _permissionChecker.CheckAsync(CrestCreates.Application.Contracts.Permissions.PlatformHttpPermissions.Users.Manage);
            var roles = await _roleRepository.GetListAsync(
                role => role.Name == input.Role && role.TenantId == user.TenantId,
                cancellationToken);
            var role = roles.SingleOrDefault();
            if (role is not null)
            {
                await _userRoleRepository.InsertAsync(
                    new CrestCreates.Domain.Permission.UserRole(Guid.NewGuid(), user.Id, role.Id, user.TenantId),
                    cancellationToken);
            }
        }

        return new IdentityUserDto
        {
            Id = user.Id,
            UserName = user.UserName,
            Email = user.Email,
            IsActive = user.IsActive,
            Role = input.Role,
        };
    }

    public async Task<IdentityUserDto?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await _permissionChecker.CheckAsync(HelpdeskPermissions.Agents.Get);
        var user = await _userRepository.GetAsync(id, cancellationToken);
        if (user == null) return null;
        return new IdentityUserDto
        {
            Id = user.Id,
            UserName = user.UserName!,
            Email = user.Email!,
            IsActive = user.IsActive,
        };
    }

    [UnitOfWorkMo]
    public async Task<IdentityUserDto> DeactivateAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await _permissionChecker.CheckAsync(HelpdeskPermissions.Agents.Update);
        if (await _userRepository.GetAsync(id, cancellationToken) == null)
            throw new KeyNotFoundException("Agent not found");

        await _userAppService.SetActiveAsync(id, false, cancellationToken);
        var user = await _userRepository.GetAsync(id, cancellationToken)
            ?? throw new KeyNotFoundException("Agent not found");
        return new IdentityUserDto
        {
            Id = user.Id,
            UserName = user.UserName!,
            Email = user.Email!,
            IsActive = user.IsActive,
        };
    }
}
