using System.Data.Common;

namespace CrestCreates.Data.TenantTarget;

/// <summary>
/// Creates host-directory connections. Implementations must bind the host target in an
/// isolated scope with execution-context flow suppressed so a tenant frame or managed
/// unit-of-work connection cannot leak into directory reads.
/// </summary>
public interface ITenantDatabaseDirectoryContextFactory
{
    DbConnection CreateConnection();
}