using System;

namespace CrestCreates.Data.TenantTarget;

public sealed record TenantDatabaseTarget(
    Guid TenantId,
    string Name,
    string? ConnectionString,
    string? Key,
    bool IsActive);