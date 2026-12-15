using System;
using System.Collections.Generic;

namespace CrestCreates.Application.Contracts.DTOs.Organization;

public class OrganizationUnitDto
{
    public string Id { get; set; } = string.Empty;
    public string? ParentId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Code { get; set; }
    public int SortOrder { get; set; }
    public bool IsActive { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public class CreateOrganizationUnitDto
{
    public string? Id { get; set; }
    public string? ParentId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Code { get; set; }
    public int SortOrder { get; set; }
}

public class UpdateOrganizationUnitDto
{
    public string? ParentId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Code { get; set; }
    public int SortOrder { get; set; }
}

public class PositionDto
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Code { get; set; }
    public bool IsActive { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public class CreatePositionDto
{
    public string? Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Code { get; set; }
}

public class UpdatePositionDto
{
    public string Name { get; set; } = string.Empty;
    public string? Code { get; set; }
}

public class OrganizationMembershipDto
{
    public string Id { get; set; } = string.Empty;
    public string UserId { get; set; } = string.Empty;
    public string OrganizationUnitId { get; set; } = string.Empty;
    public string? PositionId { get; set; }
    public bool IsPrimary { get; set; }
    public bool IsActive { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public class AssignOrganizationMembershipDto
{
    public string UserId { get; set; } = string.Empty;
    public string OrganizationUnitId { get; set; } = string.Empty;
    public string? PositionId { get; set; }
    public bool IsPrimary { get; set; }
}

public class OrganizationUserContextDto
{
    public string UserId { get; set; } = string.Empty;
    public string? PrimaryOrganizationUnitId { get; set; }
    public IReadOnlyList<string> OrganizationUnitIds { get; set; } = Array.Empty<string>();
    public IReadOnlyList<string> PositionIds { get; set; } = Array.Empty<string>();
    public IReadOnlyList<string> RoleIds { get; set; } = Array.Empty<string>();
}
