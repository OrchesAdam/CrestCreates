using System.Diagnostics.CodeAnalysis;
using Microsoft.EntityFrameworkCore;

namespace SaaSHelpdesk.EntityFrameworkCore.TenantSchema;

/// <summary>
/// Schema of an isolated tenant database: business data plus tenant-scoped settings, feature
/// values and audit logs. Authorization and identity rows exist only in the host directory, so
/// this model never contains Users/Roles/UserRoles/PermissionGrants/RefreshTokens/
/// IdentitySecurityLogs/Tenants/TenantConnectionStrings/TenantInitializationRecords.
/// </summary>
[UnconditionalSuppressMessage("Trimming", "IL2026:Members annotated with 'RequiresUnreferencedCodeAttribute' require dynamic access otherwise can break functionality when trimming application code", Justification = "EF Core DbContext is not fully trim-compatible")]
public class HelpdeskTenantDbContext : HelpdeskBusinessDbContext
{
    public HelpdeskTenantDbContext(DbContextOptions<HelpdeskTenantDbContext> options) : base(options)
    {
    }
}
