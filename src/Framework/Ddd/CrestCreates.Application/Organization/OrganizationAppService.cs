using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Application.Contracts.DTOs.Organization;
using CrestCreates.Application.Contracts.Interfaces;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.Domain.Repositories.Permission;
using CrestCreates.Domain.Shared.Attributes;
using CrestCreates.MultiTenancy.Abstract;
using CrestCreates.Organization.Abstractions;

namespace CrestCreates.Application.Organization;

[CrestService]
public class OrganizationAppService : IOrganizationAppService
{
    private readonly IOrganizationStore _store;
    private readonly IOrganizationHierarchyService _hierarchy;
    private readonly IOrganizationIdentityService _identity;
    private readonly ICurrentTenant _currentTenant;
    private readonly IPermissionChecker _permissionChecker;
    private readonly IUserRepository _userRepository;

    public OrganizationAppService(
        IOrganizationStore store,
        IOrganizationHierarchyService hierarchy,
        IOrganizationIdentityService identity,
        ICurrentTenant currentTenant,
        IPermissionChecker permissionChecker,
        IUserRepository userRepository)
    {
        _store = store;
        _hierarchy = hierarchy;
        _identity = identity;
        _currentTenant = currentTenant;
        _permissionChecker = permissionChecker;
        _userRepository = userRepository;
    }

    public async Task<IReadOnlyList<OrganizationUnitDto>> GetUnitsAsync(CancellationToken cancellationToken = default)
    {
        await EnsureReadGrantedAsync();
        var tenantId = RequireTenantId();
        var units = await _store.GetOrganizationUnitsAsync(tenantId, cancellationToken);
        return units
            .OrderBy(unit => unit.SortOrder)
            .ThenBy(unit => unit.Name, StringComparer.Ordinal)
            .Select(MapUnit)
            .ToArray();
    }

    public async Task<OrganizationUnitDto> CreateUnitAsync(
        CreateOrganizationUnitDto input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        await EnsureManageGrantedAsync();
        var tenantId = RequireTenantId();
        var name = NormalizeName(input.Name);
        var unitId = string.IsNullOrWhiteSpace(input.Id)
            ? Guid.NewGuid().ToString("N")
            : NormalizeId(input.Id, nameof(input.Id));

        if (await _store.GetOrganizationUnitByIdAsync(unitId, tenantId, cancellationToken) is not null)
        {
            throw new ArgumentException($"部门 '{unitId}' 已存在");
        }

        var parentId = NormalizeOptionalId(input.ParentId, nameof(input.ParentId));
        await ValidateParentAsync(parentId, null, tenantId, cancellationToken);

        var unit = new OrganizationUnit
        {
            Id = unitId,
            TenantId = tenantId,
            Name = name,
            Code = NormalizeOptionalText(input.Code, 64, nameof(input.Code)),
            ParentId = parentId,
            SortOrder = input.SortOrder,
            IsActive = true,
            CreatedAt = DateTimeOffset.UtcNow
        };
        await _store.SaveOrganizationUnitAsync(unit, cancellationToken);
        return MapUnit(unit);
    }

    public async Task<OrganizationUnitDto> UpdateUnitAsync(
        string unitId,
        UpdateOrganizationUnitDto input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        await EnsureManageGrantedAsync();
        var tenantId = RequireTenantId();
        var normalizedUnitId = NormalizeId(unitId, nameof(unitId));
        var existing = await _store.GetOrganizationUnitByIdAsync(normalizedUnitId, tenantId, cancellationToken)
                       ?? throw new KeyNotFoundException($"部门 '{normalizedUnitId}' 不存在");
        var name = NormalizeName(input.Name);
        var parentId = NormalizeOptionalId(input.ParentId, nameof(input.ParentId));
        await ValidateParentAsync(parentId, normalizedUnitId, tenantId, cancellationToken);

        var updated = new OrganizationUnit
        {
            Id = existing.Id,
            TenantId = existing.TenantId,
            Name = name,
            Code = NormalizeOptionalText(input.Code, 64, nameof(input.Code)),
            ParentId = parentId,
            SortOrder = input.SortOrder,
            IsActive = existing.IsActive,
            CreatedAt = existing.CreatedAt
        };
        await _store.SaveOrganizationUnitAsync(updated, cancellationToken);
        return MapUnit(updated);
    }

    public async Task SetUnitActiveAsync(
        string unitId,
        bool isActive,
        CancellationToken cancellationToken = default)
    {
        await EnsureManageGrantedAsync();
        var tenantId = RequireTenantId();
        var normalizedUnitId = NormalizeId(unitId, nameof(unitId));
        var existing = await _store.GetOrganizationUnitByIdAsync(normalizedUnitId, tenantId, cancellationToken)
                       ?? throw new KeyNotFoundException($"部门 '{normalizedUnitId}' 不存在");

        await _store.SaveOrganizationUnitAsync(
            new OrganizationUnit
            {
                Id = existing.Id,
                TenantId = existing.TenantId,
                Name = existing.Name,
                Code = existing.Code,
                ParentId = existing.ParentId,
                SortOrder = existing.SortOrder,
                IsActive = isActive,
                CreatedAt = existing.CreatedAt
            },
            cancellationToken);
    }

    public async Task<IReadOnlyList<PositionDto>> GetPositionsAsync(CancellationToken cancellationToken = default)
    {
        await EnsureReadGrantedAsync();
        var tenantId = RequireTenantId();
        var positions = await _store.GetPositionsAsync(tenantId, cancellationToken);
        return positions
            .OrderBy(position => position.Name, StringComparer.Ordinal)
            .Select(MapPosition)
            .ToArray();
    }

    public async Task<PositionDto> CreatePositionAsync(
        CreatePositionDto input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        await EnsureManageGrantedAsync();
        var tenantId = RequireTenantId();
        var name = NormalizeName(input.Name);
        var positionId = string.IsNullOrWhiteSpace(input.Id)
            ? Guid.NewGuid().ToString("N")
            : NormalizeId(input.Id, nameof(input.Id));

        if (await _store.GetPositionByIdAsync(positionId, tenantId, cancellationToken) is not null)
        {
            throw new ArgumentException($"岗位 '{positionId}' 已存在");
        }

        var position = new Position
        {
            Id = positionId,
            TenantId = tenantId,
            Name = name,
            Code = NormalizeOptionalText(input.Code, 64, nameof(input.Code)),
            IsActive = true,
            CreatedAt = DateTimeOffset.UtcNow
        };
        await _store.SavePositionAsync(position, cancellationToken);
        return MapPosition(position);
    }

    public async Task<PositionDto> UpdatePositionAsync(
        string positionId,
        UpdatePositionDto input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        await EnsureManageGrantedAsync();
        var tenantId = RequireTenantId();
        var normalizedPositionId = NormalizeId(positionId, nameof(positionId));
        var existing = await _store.GetPositionByIdAsync(normalizedPositionId, tenantId, cancellationToken)
                       ?? throw new KeyNotFoundException($"岗位 '{normalizedPositionId}' 不存在");

        var updated = new Position
        {
            Id = existing.Id,
            TenantId = existing.TenantId,
            Name = NormalizeName(input.Name),
            Code = NormalizeOptionalText(input.Code, 64, nameof(input.Code)),
            IsActive = existing.IsActive,
            CreatedAt = existing.CreatedAt
        };
        await _store.SavePositionAsync(updated, cancellationToken);
        return MapPosition(updated);
    }

    public async Task SetPositionActiveAsync(
        string positionId,
        bool isActive,
        CancellationToken cancellationToken = default)
    {
        await EnsureManageGrantedAsync();
        var tenantId = RequireTenantId();
        var normalizedPositionId = NormalizeId(positionId, nameof(positionId));
        var existing = await _store.GetPositionByIdAsync(normalizedPositionId, tenantId, cancellationToken)
                       ?? throw new KeyNotFoundException($"岗位 '{normalizedPositionId}' 不存在");

        await _store.SavePositionAsync(
            new Position
            {
                Id = existing.Id,
                TenantId = existing.TenantId,
                Name = existing.Name,
                Code = existing.Code,
                IsActive = isActive,
                CreatedAt = existing.CreatedAt
            },
            cancellationToken);
    }

    public async Task<IReadOnlyList<OrganizationMembershipDto>> GetMembershipsAsync(
        string? userId = null,
        string? organizationUnitId = null,
        CancellationToken cancellationToken = default)
    {
        await EnsureReadGrantedAsync();
        var tenantId = RequireTenantId();
        IReadOnlyList<UserOrganizationMembership> memberships;

        if (!string.IsNullOrWhiteSpace(userId))
        {
            var normalizedUserId = NormalizeUserId(userId);
            memberships = await _store.GetMembershipsByUserAsync(normalizedUserId, tenantId, cancellationToken);
            if (!string.IsNullOrWhiteSpace(organizationUnitId))
            {
                var unitId = NormalizeId(organizationUnitId, nameof(organizationUnitId));
                memberships = memberships
                    .Where(membership => string.Equals(membership.OrganizationUnitId, unitId, StringComparison.Ordinal))
                    .ToArray();
            }
        }
        else if (!string.IsNullOrWhiteSpace(organizationUnitId))
        {
            var unitId = NormalizeId(organizationUnitId, nameof(organizationUnitId));
            memberships = await _store.GetMembershipsByOrganizationUnitAsync(unitId, tenantId, cancellationToken);
        }
        else
        {
            throw new ArgumentException("请指定 userId 或 organizationUnitId");
        }

        return memberships
            .OrderBy(membership => membership.CreatedAt)
            .Select(MapMembership)
            .ToArray();
    }

    public async Task<OrganizationMembershipDto> AssignMembershipAsync(
        AssignOrganizationMembershipDto input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        await EnsureManageGrantedAsync();
        var tenantId = RequireTenantId();
        var userId = NormalizeUserId(input.UserId);

        var user = await _userRepository.FindIdentityRecordAsync(Guid.Parse(userId), cancellationToken)
                   ?? throw new ArgumentException("用户不存在");
        if (!user.IsActive)
        {
            throw new ArgumentException("用户已停用");
        }

        if (!string.Equals(user.TenantId, tenantId, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("用户不属于当前租户");
        }

        var unitId = NormalizeId(input.OrganizationUnitId, nameof(input.OrganizationUnitId));
        var unit = await _store.GetOrganizationUnitByIdAsync(unitId, tenantId, cancellationToken)
                   ?? throw new ArgumentException($"部门 '{unitId}' 不存在");
        if (!unit.IsActive)
        {
            throw new ArgumentException($"部门 '{unitId}' 已停用");
        }

        string? positionId = null;
        if (!string.IsNullOrWhiteSpace(input.PositionId))
        {
            positionId = NormalizeId(input.PositionId, nameof(input.PositionId));
            var position = await _store.GetPositionByIdAsync(positionId, tenantId, cancellationToken)
                           ?? throw new ArgumentException($"岗位 '{positionId}' 不存在");
            if (!position.IsActive)
            {
                throw new ArgumentException($"岗位 '{positionId}' 已停用");
            }
        }

        var memberships = await _store.GetMembershipsByUserAsync(userId, tenantId, cancellationToken);
        var existing = memberships.FirstOrDefault(membership =>
            membership.IsActive && string.Equals(membership.OrganizationUnitId, unitId, StringComparison.Ordinal));

        if (input.IsPrimary)
        {
            foreach (var other in memberships.Where(membership =>
                         membership.IsActive
                         && membership.IsPrimary
                         && !string.Equals(membership.Id, existing?.Id, StringComparison.Ordinal)))
            {
                await _store.SaveMembershipAsync(CloneMembership(other, isPrimary: false), cancellationToken);
            }
        }

        var membership = new UserOrganizationMembership
        {
            Id = existing?.Id ?? Guid.NewGuid().ToString("N"),
            TenantId = tenantId,
            UserId = userId,
            OrganizationUnitId = unitId,
            PositionId = positionId,
            IsPrimary = input.IsPrimary,
            IsActive = true,
            CreatedAt = existing?.CreatedAt ?? DateTimeOffset.UtcNow
        };
        await _store.SaveMembershipAsync(membership, cancellationToken);
        return MapMembership(membership);
    }

    public async Task RemoveMembershipAsync(
        string membershipId,
        string userId,
        CancellationToken cancellationToken = default)
    {
        await EnsureManageGrantedAsync();
        var tenantId = RequireTenantId();
        var normalizedUserId = NormalizeUserId(userId);
        var normalizedMembershipId = NormalizeId(membershipId, nameof(membershipId));

        var memberships = await _store.GetMembershipsByUserAsync(normalizedUserId, tenantId, cancellationToken);
        var membership = memberships.FirstOrDefault(entry =>
                             string.Equals(entry.Id, normalizedMembershipId, StringComparison.Ordinal))
                         ?? throw new KeyNotFoundException($"成员关系 '{normalizedMembershipId}' 不存在");

        if (!membership.IsActive)
        {
            return;
        }

        await _store.SaveMembershipAsync(CloneMembership(membership, isActive: false), cancellationToken);
    }

    public async Task<OrganizationUserContextDto> GetUserContextAsync(
        string userId,
        CancellationToken cancellationToken = default)
    {
        await EnsureReadGrantedAsync();
        var tenantId = RequireTenantId();
        var normalizedUserId = NormalizeUserId(userId);
        var context = await _identity.GetContextAsync(normalizedUserId, tenantId, cancellationToken);
        return new OrganizationUserContextDto
        {
            UserId = context.UserId,
            PrimaryOrganizationUnitId = context.PrimaryOrganizationUnitId,
            OrganizationUnitIds = context.OrganizationUnitIds,
            PositionIds = context.PositionIds,
            RoleIds = context.RoleIds
        };
    }

    private async Task ValidateParentAsync(
        string? parentId,
        string? currentUnitId,
        string tenantId,
        CancellationToken cancellationToken)
    {
        if (parentId is null)
        {
            return;
        }

        if (currentUnitId is not null && string.Equals(parentId, currentUnitId, StringComparison.Ordinal))
        {
            throw new ArgumentException("上级部门不能是自身");
        }

        var parent = await _store.GetOrganizationUnitByIdAsync(parentId, tenantId, cancellationToken)
                     ?? throw new ArgumentException($"上级部门 '{parentId}' 不存在");
        if (!parent.IsActive)
        {
            throw new ArgumentException($"上级部门 '{parentId}' 已停用");
        }

        if (currentUnitId is not null
            && await _hierarchy.IsDescendantOfAsync(parentId, currentUnitId, tenantId, cancellationToken))
        {
            throw new ArgumentException("不允许把部门移动到其下级部门，会形成循环");
        }
    }

    private string RequireTenantId()
    {
        var tenantId = _currentTenant.Id;
        if (string.IsNullOrWhiteSpace(tenantId))
        {
            throw new InvalidOperationException("组织管理需要租户上下文，宿主上下文不支持");
        }

        return tenantId;
    }

    private Task EnsureReadGrantedAsync() => _permissionChecker.CheckAsync(OrganizationManagementPermissions.Read);

    private Task EnsureManageGrantedAsync() => _permissionChecker.CheckAsync(OrganizationManagementPermissions.Manage);

    private static string NormalizeName(string value)
        => NormalizeOptionalText(value, 200, nameof(value))
           ?? throw new ArgumentException("名称不能为空", nameof(value));

    private static string? NormalizeOptionalText(string? value, int maxLength, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        if (trimmed.Length > maxLength)
        {
            throw new ArgumentException($"长度不能超过 {maxLength}", parameterName);
        }

        return trimmed;
    }

    private static string? NormalizeOptionalId(string? value, string parameterName)
        => string.IsNullOrWhiteSpace(value) ? null : NormalizeId(value, parameterName);

    private static string NormalizeId(string value, string parameterName)
    {
        var trimmed = (value ?? string.Empty).Trim();
        if (trimmed.Length is 0 or > 128)
        {
            throw new ArgumentException("标识长度必须在 1-128 之间", parameterName);
        }

        foreach (var character in trimmed)
        {
            var valid = character is >= 'a' and <= 'z'
                or >= 'A' and <= 'Z'
                or >= '0' and <= '9'
                or '-' or '_' or '.';
            if (!valid)
            {
                throw new ArgumentException("标识只能包含字母、数字、'-'、'_'、'.'", parameterName);
            }
        }

        return trimmed;
    }

    private static string NormalizeUserId(string? value)
    {
        if (!Guid.TryParse(value, out var userId))
        {
            throw new ArgumentException("用户 ID 必须是 GUID", nameof(value));
        }

        return userId.ToString();
    }

    private static OrganizationUnitDto MapUnit(OrganizationUnit unit) => new()
    {
        Id = unit.Id,
        ParentId = unit.ParentId,
        Name = unit.Name,
        Code = unit.Code,
        SortOrder = unit.SortOrder,
        IsActive = unit.IsActive,
        CreatedAt = unit.CreatedAt
    };

    private static PositionDto MapPosition(Position position) => new()
    {
        Id = position.Id,
        Name = position.Name,
        Code = position.Code,
        IsActive = position.IsActive,
        CreatedAt = position.CreatedAt
    };

    private static OrganizationMembershipDto MapMembership(UserOrganizationMembership membership) => new()
    {
        Id = membership.Id,
        UserId = membership.UserId,
        OrganizationUnitId = membership.OrganizationUnitId,
        PositionId = membership.PositionId,
        IsPrimary = membership.IsPrimary,
        IsActive = membership.IsActive,
        CreatedAt = membership.CreatedAt
    };

    private static UserOrganizationMembership CloneMembership(
        UserOrganizationMembership membership,
        bool? isPrimary = null,
        bool? isActive = null) => new()
    {
        Id = membership.Id,
        TenantId = membership.TenantId,
        UserId = membership.UserId,
        OrganizationUnitId = membership.OrganizationUnitId,
        PositionId = membership.PositionId,
        IsPrimary = isPrimary ?? membership.IsPrimary,
        IsActive = isActive ?? membership.IsActive,
        CreatedAt = membership.CreatedAt
    };
}
