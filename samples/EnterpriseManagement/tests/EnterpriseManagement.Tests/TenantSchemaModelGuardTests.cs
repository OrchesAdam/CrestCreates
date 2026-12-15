using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using EnterpriseManagement.EntityFrameworkCore.TenantSchema;
using Xunit;

namespace EnterpriseManagement.Tests;

/// <summary>
/// B4: the ERP tenant business schema must never model identity, authorization or tenant
/// directory tables. The host directory is their only persistence truth.
/// </summary>
public class TenantSchemaModelGuardTests
{
    [Fact]
    public void Tenant_context_model_excludes_identity_authorization_and_directory_tables()
    {
        var options = new DbContextOptionsBuilder<ErpTenantDbContext>()
            .UseNpgsql("Host=localhost;Database=model-guard;Username=guard;Password=guard")
            .Options;
        using var context = new ErpTenantDbContext(options);

        var tables = context.Model.GetEntityTypes()
            .Select(entity => entity.GetTableName())
            .Where(name => name is not null)
            .Distinct()
            .ToList();

        tables.Should().NotContain(new[]
        {
            "Users",
            "Roles",
            "UserRoles",
            "PermissionGrants",
            "ResourceAclEntries",
            "RefreshTokens",
            "IdentitySecurityLogs",
            "Tenants",
            "TenantConnectionStrings",
            "TenantInitializationRecords",
        });

        tables.Should().Contain(new[]
        {
            "Materials",
            "PurchaseOrders",
            "SettingValues",
            "FeatureValues",
            "AuditLogs",
        });
    }
}
