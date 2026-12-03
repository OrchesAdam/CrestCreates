using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.Core.Abstractions.Identity;
using CrestCreates.Domain.Permission;
using CrestCreates.Domain.Repositories.Permission;
using CrestCreates.Domain.Shared.Permissions;
using CrestCreates.MultiTenancy.Abstract;
using Microsoft.Extensions.Logging;

namespace CrestCreates.Authorization;

/// <summary>
/// Resolves the execution frame exactly once per request: claims enter the authorization kernel
/// only here, the superadmin fact comes from the directory identity record (never the
/// <c>is_super_admin</c> claim), and the tenant boundary is decided from the identity record's
/// tenant binding — provider subjects use the binding their authentication handler asserts —
/// instead of comparing attacker-controlled claims with the resolved context.
/// </summary>
public sealed class ExecutionFrameResolver : IExecutionFrameResolver
{
    private readonly ICurrentPrincipalAccessor _principalAccessor;
    private readonly IUserRepository _userRepository;
    private readonly IPermissionGrantManager _permissionGrantManager;
    private readonly IRoleRepository _roleRepository;
    private readonly ICurrentTenant _currentTenant;
    private readonly ILogger<ExecutionFrameResolver> _logger;

    public ExecutionFrameResolver(
        ICurrentPrincipalAccessor principalAccessor,
        IUserRepository userRepository,
        IPermissionGrantManager permissionGrantManager,
        IRoleRepository roleRepository,
        ICurrentTenant currentTenant,
        ILogger<ExecutionFrameResolver> logger)
    {
        _principalAccessor = principalAccessor;
        _userRepository = userRepository;
        _permissionGrantManager = permissionGrantManager;
        _roleRepository = roleRepository;
        _currentTenant = currentTenant;
        _logger = logger;
    }

    public async Task<ExecutionFrameResolution> ResolveAsync(
        ExecutionFrameResolutionContext context,
        CancellationToken cancellationToken = default)
    {
        var tenantId = TenantId.From(_currentTenant.Id);
        var principal = _principalAccessor.Principal;

        if (principal?.Identity?.IsAuthenticated != true)
        {
            return ExecutionFrameResolution.Success(ExecutionFrame.CreateAnonymous(tenantId));
        }

        var subjectId = SubjectId.From(
            principal.FindFirst(ClaimTypes.NameIdentifier)?.Value
            ?? principal.FindFirst("sub")?.Value);
        if (subjectId is null)
        {
            _logger.LogWarning("Admission rejected: authenticated principal carries no subject identity");
            return ExecutionFrameResolution.Rejected(ExecutionFrameRejection.IdentityNotActive);
        }

        var authenticationProvider = principal
            .FindFirst(AuthenticationProviderClaimTypes.AuthenticationProvider)?.Value?.Trim();
        var isProviderSubject = !string.IsNullOrEmpty(authenticationProvider);
        var roleNames = Array.Empty<string>();

        // Authentication-provider subjects (e.g. portal API keys) are established by their
        // handler against the resolved tenant's data and are never superadmin; identity grants
        // do not apply to them. They therefore have no directory record requirement.
        User? identity = null;
        if (!isProviderSubject)
        {
            identity = Guid.TryParse(subjectId.Value, out var subjectGuid)
                ? await _userRepository.FindIdentityRecordAsync(subjectGuid, cancellationToken)
                : null;

            if (identity is not { IsActive: true })
            {
                _logger.LogWarning(
                    "Admission rejected: no active identity record for subject {SubjectId}", subjectId.Value);
                return ExecutionFrameResolution.Rejected(ExecutionFrameRejection.IdentityNotActive);
            }
        }

        var isSuperAdmin = identity?.IsSuperAdmin == true;

        // Directory records are the tenant-binding truth for identity subjects. Provider subjects
        // have no record; their authentication handler asserts the binding as a claim (the same
        // fact the retired boundary middleware compared), and it is never attacker-controlled.
        var subjectTenantId = identity is not null
            ? TenantId.From(identity.TenantId)
            : isProviderSubject
                ? TenantId.From(principal.FindFirst("tenantid")?.Value)
                : null;

        if (!isSuperAdmin && !IsTenantBoundarySatisfied(subjectTenantId, tenantId, context))
        {
            _logger.LogWarning(
                "Admission rejected: subject tenant {SubjectTenantId} may not enter tenant context {TenantId}",
                subjectTenantId?.Value ?? "(host)",
                tenantId?.Value ?? "(host)");
            return ExecutionFrameResolution.Rejected(ExecutionFrameRejection.TenantBoundaryViolation);
        }

        var providerRoleKeys = Array.Empty<ProviderRoleKey>();
        var roleIds = Array.Empty<RoleId>();
        if (isProviderSubject)
        {
            // A malformed provider claim cannot form provider role keys; the frame then carries
            // no grants and every permission check fails closed.
            if (!authenticationProvider!.Contains(':', StringComparison.Ordinal))
            {
                roleNames = ReadRoleNames(principal);
                providerRoleKeys = roleNames
                    .Select(roleName => new ProviderRoleKey(authenticationProvider, roleName))
                    .Distinct()
                    .ToArray();
            }
        }
        else if (identity is not null && subjectTenantId == tenantId)
        {
            // A token may outlive role removal or recreation. Resolve current memberships by
            // directory subject id and only admit roles belonging to this execution tenant.
            var memberships = await _roleRepository.GetByUserIdAsync(identity.Id, cancellationToken);
            var roles = memberships
                .Where(role => role.IsActive && TenantId.From(role.TenantId) == tenantId)
                .ToArray();
            roleIds = roles.Select(role => new RoleId(role.Id)).Distinct().ToArray();
            roleNames = roles.Select(role => role.Name).Distinct(StringComparer.Ordinal).ToArray();
        }

        IReadOnlyList<PermissionName> permissions;
        if (isSuperAdmin)
        {
            // Superadmin admission is the identity fact itself; no grant rows are needed.
            permissions = Array.Empty<PermissionName>();
        }
        else if (isProviderSubject)
        {
            permissions = providerRoleKeys.Length == 0
                ? Array.Empty<PermissionName>()
                : await _permissionGrantManager.GetEffectivePermissionsAsync(
                    subjectId.Value, providerRoleKeys, tenantId, cancellationToken);
        }
        else
        {
            permissions = await _permissionGrantManager.GetEffectivePermissionsAsync(
                subjectId.Value, roleIds, tenantId, cancellationToken);
        }

        return ExecutionFrameResolution.Success(new ExecutionFrame(
            isAuthenticated: true,
            isSuperAdmin: isSuperAdmin,
            subjectId: subjectId,
            tenantId: tenantId,
            subjectTenantId: subjectTenantId,
            authenticationProvider: isProviderSubject ? authenticationProvider : null,
            roleNames: roleNames,
            roleIds: roleIds,
            providerRoleKeys: providerRoleKeys,
            permissions: permissions));
    }

    private static bool IsTenantBoundarySatisfied(
        TenantId? subjectTenantId,
        TenantId? tenantId,
        ExecutionFrameResolutionContext context)
    {
        if (tenantId is not null)
        {
            // A blank binding never enters a tenant context: record-backed subjects always carry
            // their directory tenant, and provider claims are the handler's binding assertion.
            return subjectTenantId is not null && subjectTenantId == tenantId;
        }

        // Host context: a subject with a tenant binding may only enter when the endpoint is
        // explicitly tenant-agnostic and allows tenant principals without a context.
        return subjectTenantId is null
            || (context.IsTenantAgnosticEndpoint && context.AllowTenantPrincipalWithoutContext);
    }

    private static string[] ReadRoleNames(ClaimsPrincipal principal)
    {
        return principal.FindAll(ClaimTypes.Role)
            .Concat(principal.FindAll("role"))
            .Select(claim => claim.Value.Trim())
            .Where(roleName => roleName.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
    }
}
