using CrestCreates.Core.Abstractions.Identity;
using CrestCreates.Application.Contracts.Permissions;
using CrestCreates.Domain.Permission;
using CrestCreates.Domain.Repositories.Permission;
using CrestCreates.Domain.Settings;
using CrestCreates.Domain.Shared;
using CrestCreates.Domain.Shared.Settings;
using CrestCreates.Domain.Shared.Permissions;
using CrestCreates.MultiTenancy.Abstract;
using CrestCreates.Organization.Abstractions;
using CrestCreates.Security.Abstractions;
using EnterpriseManagement.Domain.Entities;
using EnterpriseManagement.Domain.Shared.Constants;
using EnterpriseManagement.Domain.Shared.Enums;
using EnterpriseManagement.Domain.Shared.Permissions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace EnterpriseManagement.EntityFrameworkCore;

public class ErpDataSeeder : IDataSeeder
{
    private const string GrantProvenancePrefix = "Erp.PermissionDefaults.Grant|";
    private const string IssuedProvenanceValue = "1";
    private const string OperatorRemovedProvenanceValue = "0";

    private readonly EnterpriseManagementDbContext _dbContext;
    private readonly ErpHostDirectory _hostDirectory;
    private readonly IPermissionGrantRepository _grantRepository;
    private readonly IPasswordHasher _passwordHasher;
    private readonly IConfiguration _configuration;
    private readonly ILogger<ErpDataSeeder> _logger;
    private readonly IOrganizationStore _organizationStore;
    private readonly IDataPermissionScopeRuleStore _scopeRuleStore;

    public ErpDataSeeder(
        EnterpriseManagementDbContext dbContext,
        ErpHostDirectory hostDirectory,
        IPermissionGrantRepository grantRepository,
        IPasswordHasher passwordHasher,
        IConfiguration configuration,
        ILogger<ErpDataSeeder> logger,
        IOrganizationStore organizationStore,
        IDataPermissionScopeRuleStore scopeRuleStore)
    {
        _dbContext = dbContext;
        _hostDirectory = hostDirectory;
        _grantRepository = grantRepository;
        _passwordHasher = passwordHasher;
        _configuration = configuration;
        _logger = logger;
        _organizationStore = organizationStore;
        _scopeRuleStore = scopeRuleStore;
    }

    public async Task SeedAsync(CancellationToken cancellationToken = default)
    {
        await SeedMasterDataAsync(cancellationToken);
        await SeedProcurementIdentityAsync(cancellationToken);
        await SeedSalesIdentityAsync(cancellationToken);
        await SeedOaIdentityAsync(cancellationToken);
        await SeedOrganizationAsync(cancellationToken);
        await SeedCustomerDataScopeAsync(cancellationToken);
        await SeedSecondaryTenantAsync(cancellationToken);
    }

    /// <summary>
    /// The primary demo tenant is the configured seed tenant, never "whichever row happens to be
    /// first": after the dual-tenant seed a second row exists and insertion order is not a contract.
    /// </summary>
    private async Task<Tenant?> FindPrimaryTenantAsync(CancellationToken cancellationToken)
    {
        var tenantName = _configuration["SeedIdentity:TenantId"] ?? "host";
        var tenant = await _hostDirectory.Context.Tenants.FirstOrDefaultAsync(
            entry => entry.Name == tenantName, cancellationToken);
        return tenant ?? await _hostDirectory.Context.Tenants
            .OrderBy(entry => entry.CreationTime)
            .FirstOrDefaultAsync(cancellationToken);
    }

    private async Task SeedMasterDataAsync(CancellationToken cancellationToken)
    {
        if (await _dbContext.Materials.AnyAsync(cancellationToken))
            return;

        var tenant = await FindPrimaryTenantAsync(cancellationToken);
        var tenantId = tenant?.Id ?? Guid.Empty;

        var pcs = new UnitOfMeasure(Guid.NewGuid(), "PCS", "件", tenantId);
        var kg = new UnitOfMeasure(Guid.NewGuid(), "KG", "千克", tenantId);
        kg.SetPrecision(3);
        var meter = new UnitOfMeasure(Guid.NewGuid(), "M", "米", tenantId);
        _dbContext.UnitsOfMeasure.AddRange(pcs, kg, meter);

        var rawCategory = new MaterialCategory(Guid.NewGuid(), "RAW", "原材料", tenantId);
        var semiCategory = new MaterialCategory(Guid.NewGuid(), "SEMI", "半成品", tenantId);
        var finishedCategory = new MaterialCategory(Guid.NewGuid(), "FG", "成品", tenantId);
        _dbContext.MaterialCategories.AddRange(rawCategory, semiCategory, finishedCategory);

        var rawWarehouse = new Warehouse(Guid.NewGuid(), "WH-RAW", "原材料仓", tenantId);
        rawWarehouse.SetAddress("厂区 A 栋 1 层");
        var fgWarehouse = new Warehouse(Guid.NewGuid(), "WH-FG", "成品仓", tenantId);
        fgWarehouse.SetAddress("厂区 B 栋 1 层");
        _dbContext.Warehouses.AddRange(rawWarehouse, fgWarehouse);

        _dbContext.StorageLocations.AddRange(
            new StorageLocation(Guid.NewGuid(), rawWarehouse.Id, "A-01", "A 区 01 架", tenantId),
            new StorageLocation(Guid.NewGuid(), rawWarehouse.Id, "A-02", "A 区 02 架", tenantId),
            new StorageLocation(Guid.NewGuid(), fgWarehouse.Id, "B-01", "B 区 01 架", tenantId));

        var supplier1 = new Supplier(Guid.NewGuid(), "SUP-001", "华东金属材料有限公司", tenantId);
        supplier1.SetContactName("张经理");
        supplier1.SetPhone("021-55550001");
        supplier1.SetPaymentTermsDays(30);
        var supplier2 = new Supplier(Guid.NewGuid(), "SUP-002", "南方电子元件厂", tenantId);
        supplier2.SetContactName("李经理");
        supplier2.SetPhone("0755-55550002");
        supplier2.SetPaymentTermsDays(45);
        _dbContext.Suppliers.AddRange(supplier1, supplier2);

        var customer1 = new Customer(Guid.NewGuid(), "CUS-001", "北方机械制造有限公司", tenantId);
        customer1.SetContactName("王采购");
        customer1.SetCreditLimit(200000m);
        var customer2 = new Customer(Guid.NewGuid(), "CUS-002", "西部装备集团", tenantId);
        customer2.SetContactName("赵采购");
        customer2.SetCreditLimit(500000m);
        _dbContext.Customers.AddRange(customer1, customer2);

        var steel = new Material(Guid.NewGuid(), "MAT-STEEL-01", "45# 圆钢", pcs.Id, tenantId);
        steel.SetSpecification("Φ50mm");
        steel.SetMaterialType(MaterialType.Purchased);
        steel.SetCategory(rawCategory.Id);
        steel.SetDefaultWarehouse(rawWarehouse.Id);
        steel.SetSafetyStock(100m);
        steel.SetLeadTimeDays(7);

        var motor = new Material(Guid.NewGuid(), "MAT-MOTOR-01", "伺服电机 750W", pcs.Id, tenantId);
        motor.SetMaterialType(MaterialType.Purchased);
        motor.SetCategory(rawCategory.Id);
        motor.SetDefaultWarehouse(rawWarehouse.Id);
        motor.SetSafetyStock(20m);
        motor.SetLeadTimeDays(14);

        var housing = new Material(Guid.NewGuid(), "MAT-HOUSING-01", "铝合金壳体", pcs.Id, tenantId);
        housing.SetMaterialType(MaterialType.Purchased);
        housing.SetCategory(rawCategory.Id);
        housing.SetDefaultWarehouse(rawWarehouse.Id);
        housing.SetSafetyStock(50m);
        housing.SetLeadTimeDays(10);

        var subAssembly = new Material(Guid.NewGuid(), "SEMI-DRIVE-01", "驱动组件", pcs.Id, tenantId);
        subAssembly.SetMaterialType(MaterialType.Manufactured);
        subAssembly.SetCategory(semiCategory.Id);
        subAssembly.SetDefaultWarehouse(rawWarehouse.Id);
        subAssembly.SetSafetyStock(10m);

        var product = new Material(Guid.NewGuid(), "FG-PUMP-01", "智能增压泵 X1", pcs.Id, tenantId);
        product.SetMaterialType(MaterialType.Manufactured);
        product.SetCategory(finishedCategory.Id);
        product.SetDefaultWarehouse(fgWarehouse.Id);
        product.SetSafetyStock(30m);
        product.SetLeadTimeDays(5);

        _dbContext.Materials.AddRange(steel, motor, housing, subAssembly, product);

        var driveBom = new Bom(Guid.NewGuid(), subAssembly.Id, "V1.0", tenantId);
        driveBom.ReplaceLines(new[]
        {
            new BomLine(Guid.NewGuid(), driveBom.Id, motor.Id, 1m, 1, tenantId),
            new BomLine(Guid.NewGuid(), driveBom.Id, housing.Id, 1m, 2, tenantId)
        });
        driveBom.Activate();

        var productBom = new Bom(Guid.NewGuid(), product.Id, "V1.0", tenantId);
        productBom.ReplaceLines(new[]
        {
            new BomLine(Guid.NewGuid(), productBom.Id, subAssembly.Id, 1m, 1, tenantId),
            new BomLine(Guid.NewGuid(), productBom.Id, steel.Id, 2m, 2, tenantId)
        });
        productBom.Activate();

        _dbContext.Boms.AddRange(driveBom, productBom);

        // The seeder writes entities directly (bypassing the AppService audit pipeline),
        // so stamp creation audit here to avoid DateTime.MinValue surfacing as year 1901.
        var now = DateTime.UtcNow;
        foreach (var entry in _dbContext.ChangeTracker.Entries())
        {
            if (entry.Entity is CrestCreates.Domain.Shared.Entities.Auditing.IAuditedEntity audited)
                CrestCreates.Domain.Shared.Entities.Auditing.AuditPropertySetter.SetCreationAudit(audited, now);
        }

        await _dbContext.SaveChangesAsync(cancellationToken);
        _logger.LogInformation("Seeded ERP demo master data for tenant {TenantId}", tenantId);
    }

    /// <summary>
    /// Idempotent identity seed for the P1 approval chain: procurement-manager role, a demo
    /// approver (never the requester) and the procurement/inventory/approval permission grants.
    /// Runs on every startup, independent of whether master data was already seeded.
    /// </summary>
    private async Task SeedProcurementIdentityAsync(CancellationToken cancellationToken)
    {
        var tenant = await FindPrimaryTenantAsync(cancellationToken);
        if (tenant is null)
            return;

        var tenantId = tenant.Id.ToString();
        const string roleName = "procurement-manager";
        var userName = _configuration["SeedIdentity:ErpApproverUserName"] ?? "erp-approver";
        var email = _configuration["SeedIdentity:ErpApproverEmail"] ?? "erp-approver@localhost.local";
        var password = _configuration["SeedIdentity:ErpApproverPassword"] ?? "ErpApprover#2026";

        var role = await _hostDirectory.Context.Roles
            .FirstOrDefaultAsync(r => r.Name == roleName && r.TenantId == tenantId, cancellationToken);
        if (role is null)
        {
            role = new Role(Guid.NewGuid(), roleName, tenantId)
            {
                DisplayName = "采购审批经理",
                IsActive = true,
                CreationTime = DateTime.UtcNow
            };
            _hostDirectory.Context.Roles.Add(role);
            _logger.LogInformation("Created ERP role: {RoleName}", roleName);
        }

        var user = await _hostDirectory.Context.Users
            .FirstOrDefaultAsync(u => u.UserName == userName && u.TenantId == tenantId, cancellationToken);
        if (user is null)
        {
            user = new User(Guid.NewGuid(), userName, email, tenantId)
            {
                PasswordHash = _passwordHasher.HashPassword(password),
                IsActive = true,
                LockoutEnabled = true,
                CreationTime = DateTime.UtcNow,
                LastPasswordChangeTime = DateTime.UtcNow
            };
            _hostDirectory.Context.Users.Add(user);
            _logger.LogInformation("Created ERP approver user: {UserName}", userName);
        }

        var userRole = await _hostDirectory.Context.UserRoles
            .FirstOrDefaultAsync(ur => ur.UserId == user.Id && ur.RoleId == role.Id, cancellationToken);
        if (userRole is null)
        {
            _hostDirectory.Context.UserRoles.Add(new UserRole(Guid.NewGuid(), user.Id, role.Id, tenantId));
        }

        await _hostDirectory.Context.SaveChangesAsync(cancellationToken);

        await ReconcileRoleGrantsAsync(
            SubjectRef.ForRole(new RoleId(role.Id)),
            new TenantId(tenantId),
            ProcurementApprovalPermissions(),
            cancellationToken);
        _logger.LogInformation("ERP procurement identity seeding completed for tenant {TenantId}", tenantId);
    }

    private async Task SeedSalesIdentityAsync(CancellationToken cancellationToken)
    {
        var tenant = await FindPrimaryTenantAsync(cancellationToken);
        if (tenant is null) return;

        var tenantId = tenant.Id.ToString();
        const string roleName = ErpContractIds.SalesManagerRole;
        var role = await _hostDirectory.Context.Roles.FirstOrDefaultAsync(
            entry => entry.Name == roleName && entry.TenantId == tenantId, cancellationToken);
        if (role is null)
        {
            role = new Role(Guid.NewGuid(), roleName, tenantId)
            {
                DisplayName = "销售审批经理", IsActive = true, CreationTime = DateTime.UtcNow
            };
            _hostDirectory.Context.Roles.Add(role);
        }

        var userName = _configuration["SeedIdentity:ErpSalesApproverUserName"] ?? "erp-sales-approver";
        var user = await _hostDirectory.Context.Users.FirstOrDefaultAsync(
            entry => entry.UserName == userName && entry.TenantId == tenantId, cancellationToken);
        if (user is null && _configuration["SeedIdentity:ErpSalesApproverPassword"] is { Length: > 0 } password)
        {
            var now = DateTime.UtcNow;
            var email = _configuration["SeedIdentity:ErpSalesApproverEmail"] ?? "erp-sales-approver@localhost.local";
            user = new User(Guid.NewGuid(), userName, email, tenantId)
            {
                PasswordHash = _passwordHasher.HashPassword(password), IsActive = true,
                LockoutEnabled = true, CreationTime = now, LastPasswordChangeTime = now
            };
            _hostDirectory.Context.Users.Add(user);
        }

        if (user is not null && !await _hostDirectory.Context.UserRoles.AnyAsync(
                entry => entry.UserId == user.Id && entry.RoleId == role.Id, cancellationToken))
            _hostDirectory.Context.UserRoles.Add(new UserRole(Guid.NewGuid(), user.Id, role.Id, tenantId));

        await _hostDirectory.Context.SaveChangesAsync(cancellationToken);

        await ReconcileRoleGrantsAsync(
            SubjectRef.ForRole(new RoleId(role.Id)),
            new TenantId(tenantId),
            new[] { ErpPermissions.SalesApproval.Search, ErpPermissions.SalesApproval.Complete },
            cancellationToken);
    }

    /// <summary>
    /// P2.3 idempotent identity seed for the OA approval chain: oa-approver role, a dedicated
    /// approver user (never the requester) and the human-task read/complete grants.
    /// </summary>
    private async Task SeedOaIdentityAsync(CancellationToken cancellationToken)
    {
        var tenant = await FindPrimaryTenantAsync(cancellationToken);
        if (tenant is null)
            return;

        var tenantId = tenant.Id.ToString();
        var roleName = ErpContractIds.OaApproverRole;
        var userName = _configuration["SeedIdentity:OaApproverUserName"] ?? "oa-approver";
        var email = _configuration["SeedIdentity:OaApproverEmail"] ?? "oa-approver@localhost.local";
        var password = _configuration["SeedIdentity:OaApproverPassword"] ?? "OaApprover#2026";

        var role = await _hostDirectory.Context.Roles
            .FirstOrDefaultAsync(r => r.Name == roleName && r.TenantId == tenantId, cancellationToken);
        if (role is null)
        {
            role = new Role(Guid.NewGuid(), roleName, tenantId)
            {
                DisplayName = "OA 审批经理",
                IsActive = true,
                CreationTime = DateTime.UtcNow
            };
            _hostDirectory.Context.Roles.Add(role);
            _logger.LogInformation("Created OA role: {RoleName}", roleName);
        }

        var user = await _hostDirectory.Context.Users
            .FirstOrDefaultAsync(u => u.UserName == userName && u.TenantId == tenantId, cancellationToken);
        if (user is null)
        {
            user = new User(Guid.NewGuid(), userName, email, tenantId)
            {
                PasswordHash = _passwordHasher.HashPassword(password),
                IsActive = true,
                LockoutEnabled = true,
                CreationTime = DateTime.UtcNow,
                LastPasswordChangeTime = DateTime.UtcNow
            };
            _hostDirectory.Context.Users.Add(user);
            _logger.LogInformation("Created OA approver user: {UserName}", userName);
        }

        var userRole = await _hostDirectory.Context.UserRoles
            .FirstOrDefaultAsync(ur => ur.UserId == user.Id && ur.RoleId == role.Id, cancellationToken);
        if (userRole is null)
        {
            _hostDirectory.Context.UserRoles.Add(new UserRole(Guid.NewGuid(), user.Id, role.Id, tenantId));
        }

        await _hostDirectory.Context.SaveChangesAsync(cancellationToken);

        await ReconcileRoleGrantsAsync(
            SubjectRef.ForRole(new RoleId(role.Id)),
            new TenantId(tenantId),
            new[]
            {
                ErpPermissions.HumanTasks.Search,
                ErpPermissions.HumanTasks.Get,
                ErpPermissions.HumanTasks.Complete,
                ErpContractIds.AgentChatApprovalSearchPermission,
                ErpContractIds.AgentChatApprovalDecidePermission
            },
            cancellationToken);
        _logger.LogInformation("ERP OA identity seeding completed for tenant {TenantId}", tenantId);
    }

    private async Task SeedOrganizationAsync(CancellationToken cancellationToken)
    {
        var tenant = await FindPrimaryTenantAsync(cancellationToken);
        if (tenant is null)
            return;

        var tenantId = tenant.Id.ToString();
        await SeedOrganizationTreeAsync(
            tenantId, OrganizationUnitSeeds(), PositionSeeds(), cancellationToken);

        var procurementUserName = _configuration["SeedIdentity:ErpApproverUserName"] ?? "erp-approver";
        var salesUserName = _configuration["SeedIdentity:ErpSalesApproverUserName"] ?? "erp-sales-approver";
        var procurementUser = await _hostDirectory.Context.Users.FirstOrDefaultAsync(
            user => user.UserName == procurementUserName && user.TenantId == tenantId, cancellationToken);
        var salesUser = await _hostDirectory.Context.Users.FirstOrDefaultAsync(
            user => user.UserName == salesUserName && user.TenantId == tenantId, cancellationToken);

        await EnsureOrganizationMembershipAsync(procurementUser, "dept-procurement", "pos-procurement-manager", cancellationToken);
        await EnsureOrganizationMembershipAsync(salesUser, "dept-sales", "pos-sales-director", cancellationToken);

        _logger.LogInformation("Seeded organization demo data for tenant {TenantId}", tenantId);
    }

    private async Task SeedOrganizationTreeAsync(
        string tenantId,
        IEnumerable<(string Id, string Name, string? ParentId, int SortOrder)> units,
        IEnumerable<(string Id, string Name)> positions,
        CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;

        var existingUnitIds = (await _organizationStore.GetOrganizationUnitsAsync(tenantId, cancellationToken))
            .Select(unit => unit.Id)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var (id, name, parentId, sortOrder) in units)
        {
            if (existingUnitIds.Contains(id))
                continue;

            await _organizationStore.SaveOrganizationUnitAsync(
                new OrganizationUnit
                {
                    Id = id,
                    TenantId = tenantId,
                    Name = name,
                    ParentId = parentId,
                    SortOrder = sortOrder,
                    IsActive = true,
                    CreatedAt = now
                },
                cancellationToken);
        }

        var existingPositionIds = (await _organizationStore.GetPositionsAsync(tenantId, cancellationToken))
            .Select(position => position.Id)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var (id, name) in positions)
        {
            if (existingPositionIds.Contains(id))
                continue;

            await _organizationStore.SavePositionAsync(
                new Position
                {
                    Id = id,
                    TenantId = tenantId,
                    Name = name,
                    IsActive = true,
                    CreatedAt = now
                },
                cancellationToken);
        }
    }

    /// <summary>
    /// D6 dual-tenant demo: the second tenant owns its org tree and a non-super tenant-admin role
    /// whose grants reconcile exactly like the primary tenant's provisioning. The tenant row is
    /// inserted directly because the demo shares one database; the official creation pipeline
    /// (provisioning + bootstrap admin) is covered by the HTTP acceptance tests.
    /// </summary>
    private async Task SeedSecondaryTenantAsync(CancellationToken cancellationToken)
    {
        var tenantName = _configuration["SeedIdentity:SecondaryTenantName"] ?? "tenant-b";
        var tenant = await _hostDirectory.Context.Tenants.FirstOrDefaultAsync(
            entry => entry.Name == tenantName, cancellationToken);
        if (tenant is null)
        {
            tenant = new Tenant(Guid.NewGuid(), tenantName)
            {
                DisplayName = "示例租户 B（华东事业部）",
                IsActive = true,
                LifecycleState = TenantLifecycleState.Active,
                CreationTime = DateTime.UtcNow
            };
            tenant.MarkInitializationSucceeded();
            _hostDirectory.Context.Tenants.Add(tenant);
            await _hostDirectory.Context.SaveChangesAsync(cancellationToken);
            _logger.LogInformation("Created secondary demo tenant {TenantName} ({TenantId})", tenant.Name, tenant.Id);
        }

        var tenantId = tenant.Id.ToString();
        const string roleName = "tenant-admin";
        var role = await _hostDirectory.Context.Roles.FirstOrDefaultAsync(
            entry => entry.Name == roleName && entry.TenantId == tenantId, cancellationToken);
        if (role is null)
        {
            role = new Role(Guid.NewGuid(), roleName, tenantId)
            {
                DisplayName = "租户管理员",
                IsActive = true,
                CreationTime = DateTime.UtcNow
            };
            _hostDirectory.Context.Roles.Add(role);
        }

        var userName = _configuration["SeedIdentity:SecondaryTenantAdminUserName"] ?? "tenant-b-admin";
        var email = _configuration["SeedIdentity:SecondaryTenantAdminEmail"] ?? "tenant-b-admin@localhost.local";
        var password = _configuration["SeedIdentity:SecondaryTenantAdminPassword"] ?? "TenantBAdmin#2026";
        var user = await _hostDirectory.Context.Users.FirstOrDefaultAsync(
            entry => entry.UserName == userName && entry.TenantId == tenantId, cancellationToken);
        if (user is null)
        {
            var now = DateTime.UtcNow;
            user = new User(Guid.NewGuid(), userName, email, tenantId)
            {
                PasswordHash = _passwordHasher.HashPassword(password),
                IsActive = true,
                LockoutEnabled = true,
                CreationTime = now,
                LastPasswordChangeTime = now
            };
            _hostDirectory.Context.Users.Add(user);
        }

        if (!await _hostDirectory.Context.UserRoles.AnyAsync(
                entry => entry.UserId == user.Id && entry.RoleId == role.Id, cancellationToken))
            _hostDirectory.Context.UserRoles.Add(new UserRole(Guid.NewGuid(), user.Id, role.Id, tenantId));

        await _hostDirectory.Context.SaveChangesAsync(cancellationToken);

        await ReconcileRoleGrantsAsync(
            SubjectRef.ForRole(new RoleId(role.Id)),
            new TenantId(tenantId),
            TenantAdministrationPermissions(),
            cancellationToken);

        await SeedOrganizationTreeAsync(
            tenantId, SecondaryOrganizationUnitSeeds(), SecondaryPositionSeeds(), cancellationToken);
        await EnsureOrganizationMembershipAsync(user, "b-dept-hq", "b-pos-gm", cancellationToken);

        _logger.LogInformation("Seeded secondary tenant identity and organization for tenant {TenantId}", tenantId);
    }

    private static IEnumerable<(string Id, string Name, string? ParentId, int SortOrder)> SecondaryOrganizationUnitSeeds()
    {
        yield return ("b-dept-hq", "华东事业部", null, 0);
        yield return ("b-dept-sales", "销售部", "b-dept-hq", 10);
        yield return ("b-dept-service", "客户服务部", "b-dept-hq", 20);
    }

    private static IEnumerable<(string Id, string Name)> SecondaryPositionSeeds()
    {
        yield return ("b-pos-gm", "事业部总经理");
        yield return ("b-pos-sales-lead", "销售主管");
        yield return ("b-pos-service", "客服专员");
    }

    private static IEnumerable<string> TenantAdministrationPermissions()
    {
        yield return PlatformHttpPermissions.Users.Read;
        yield return PlatformHttpPermissions.Users.Manage;
        yield return PlatformHttpPermissions.PermissionGrants.Read;
        yield return PlatformHttpPermissions.PermissionGrants.Manage;
        yield return PlatformHttpPermissions.Organization.Read;
        yield return PlatformHttpPermissions.Organization.Manage;
        yield return PlatformHttpPermissions.Settings.Read;
        yield return PlatformHttpPermissions.Settings.Manage;
        yield return PlatformHttpPermissions.Features.Read;
        yield return PlatformHttpPermissions.Features.ManageTenant;
        yield return PlatformHttpPermissions.AuditLog.Read;
        yield return PlatformHttpPermissions.Tenants.View;
        yield return ErpPermissions.Materials.Get;
        yield return ErpPermissions.Materials.Search;
        yield return ErpPermissions.Customers.Get;
        yield return ErpPermissions.Customers.Search;
        yield return ErpPermissions.PurchaseOrders.Get;
        yield return ErpPermissions.PurchaseOrders.Search;
        yield return ErpPermissions.SalesOrders.Get;
        yield return ErpPermissions.SalesOrders.Search;
        yield return ErpPermissions.StockBalances.Get;
        yield return ErpPermissions.StockBalances.Search;
        yield return ErpPermissions.HumanTasks.Get;
        yield return ErpPermissions.HumanTasks.Search;
    }

    private async Task EnsureOrganizationMembershipAsync(
        User? user,
        string organizationUnitId,
        string positionId,
        CancellationToken cancellationToken)
    {
        if (user is null || string.IsNullOrWhiteSpace(user.TenantId))
            return;

        var userId = user.Id.ToString();
        var tenantId = user.TenantId;
        var existing = await _organizationStore.GetMembershipsByUserAsync(userId, tenantId, cancellationToken);
        if (existing.Any(membership => membership.IsActive
            && string.Equals(membership.OrganizationUnitId, organizationUnitId, StringComparison.Ordinal)))
            return;

        await _organizationStore.SaveMembershipAsync(
            new UserOrganizationMembership
            {
                Id = Guid.NewGuid().ToString("N"),
                TenantId = tenantId,
                UserId = userId,
                OrganizationUnitId = organizationUnitId,
                PositionId = positionId,
                IsPrimary = true,
                IsActive = true,
                CreatedAt = DateTimeOffset.UtcNow
            },
            cancellationToken);
    }

    /// <summary>
    /// P1.3 data-scope demo: the primary tenant resolves Customer reads by
    /// OwnOrganizationAndDescendants, sales representatives are bound to the east/south orgs,
    /// and the seeded customers carry owner + organization so the scope is observable.
    /// </summary>
    private async Task SeedCustomerDataScopeAsync(CancellationToken cancellationToken)
    {
        var tenant = await FindPrimaryTenantAsync(cancellationToken);
        if (tenant is null)
            return;

        var tenantId = tenant.Id.ToString();
        await _scopeRuleStore.SaveRuleAsync(
            new DataPermissionScopeRule
            {
                Resource = nameof(Customer),
                Action = DataPermissionAction.Read,
                TenantId = tenantId,
                ScopeKind = DataPermissionScopeKind.OwnOrganizationAndDescendants
            },
            cancellationToken);

        const string roleName = "sales-rep";
        var role = await _hostDirectory.Context.Roles.FirstOrDefaultAsync(
            entry => entry.Name == roleName && entry.TenantId == tenantId, cancellationToken);
        if (role is null)
        {
            role = new Role(Guid.NewGuid(), roleName, tenantId)
            {
                DisplayName = "销售代表",
                IsActive = true,
                CreationTime = DateTime.UtcNow
            };
            _hostDirectory.Context.Roles.Add(role);
        }

        var eastRep = await EnsureDemoUserAsync(
            tenantId,
            _configuration["SeedIdentity:ErpSalesEastUserName"] ?? "erp-sales-east",
            _configuration["SeedIdentity:ErpSalesEastEmail"] ?? "erp-sales-east@localhost.local",
            _configuration["SeedIdentity:ErpSalesEastPassword"] ?? "SalesEast#2026",
            cancellationToken);
        var southRep = await EnsureDemoUserAsync(
            tenantId,
            _configuration["SeedIdentity:ErpSalesSouthUserName"] ?? "erp-sales-south",
            _configuration["SeedIdentity:ErpSalesSouthEmail"] ?? "erp-sales-south@localhost.local",
            _configuration["SeedIdentity:ErpSalesSouthPassword"] ?? "SalesSouth#2026",
            cancellationToken);

        foreach (var user in new[] { eastRep, southRep })
        {
            if (!await _hostDirectory.Context.UserRoles.AnyAsync(
                    entry => entry.UserId == user.Id && entry.RoleId == role.Id, cancellationToken))
                _hostDirectory.Context.UserRoles.Add(new UserRole(Guid.NewGuid(), user.Id, role.Id, tenantId));
        }

        await _hostDirectory.Context.SaveChangesAsync(cancellationToken);

        await ReconcileRoleGrantsAsync(
            SubjectRef.ForRole(new RoleId(role.Id)),
            new TenantId(tenantId),
            new[] { ErpPermissions.Customers.Get, ErpPermissions.Customers.Search },
            cancellationToken);

        await EnsureOrganizationMembershipAsync(eastRep, "dept-sales-east", "pos-sales-rep", cancellationToken);
        await EnsureOrganizationMembershipAsync(southRep, "dept-sales-south", "pos-sales-rep", cancellationToken);

        var customers = await _dbContext.Customers
            .Where(customer => customer.TenantId == tenant.Id)
            .ToListAsync(cancellationToken);
        foreach (var customer in customers)
        {
            var (owner, unit) = customer.Code switch
            {
                "CUS-001" => (eastRep, "dept-sales-east"),
                "CUS-002" => (southRep, "dept-sales-south"),
                _ => ((User?)null, (string?)null)
            };
            if (owner is null || !string.IsNullOrEmpty(customer.OwnerUserId))
                continue;

            customer.SetOwnerUserId(owner.Id.ToString());
            customer.SetOrganizationUnitId(unit);
        }

        await _dbContext.SaveChangesAsync(cancellationToken);
        _logger.LogInformation("Seeded customer data-scope demo for tenant {TenantId}", tenantId);
    }

    private async Task<User> EnsureDemoUserAsync(
        string tenantId,
        string userName,
        string email,
        string password,
        CancellationToken cancellationToken)
    {
        var user = await _hostDirectory.Context.Users.FirstOrDefaultAsync(
            entry => entry.UserName == userName && entry.TenantId == tenantId, cancellationToken);
        if (user is not null)
            return user;

        var now = DateTime.UtcNow;
        user = new User(Guid.NewGuid(), userName, email, tenantId)
        {
            PasswordHash = _passwordHasher.HashPassword(password),
            IsActive = true,
            LockoutEnabled = true,
            CreationTime = now,
            LastPasswordChangeTime = now
        };
        _hostDirectory.Context.Users.Add(user);
        return user;
    }

    private static IEnumerable<(string Id, string Name, string? ParentId, int SortOrder)> OrganizationUnitSeeds()
    {
        yield return ("dept-hq", "总经理办公室", null, 0);
        yield return ("dept-sales", "销售部", "dept-hq", 10);
        yield return ("dept-sales-east", "华东大区", "dept-sales", 11);
        yield return ("dept-sales-south", "华南大区", "dept-sales", 12);
        yield return ("dept-procurement", "采购部", "dept-hq", 20);
        yield return ("dept-production", "生产部", "dept-hq", 30);
        yield return ("dept-warehouse", "仓储部", "dept-hq", 40);
        yield return ("dept-finance", "财务部", "dept-hq", 50);
        yield return ("dept-hr", "人力资源部", "dept-hq", 60);
    }

    private static IEnumerable<(string Id, string Name)> PositionSeeds()
    {
        yield return ("pos-gm", "总经理");
        yield return ("pos-sales-director", "销售总监");
        yield return ("pos-sales-rep", "销售代表");
        yield return ("pos-procurement-manager", "采购经理");
        yield return ("pos-buyer", "采购员");
        yield return ("pos-production-manager", "生产经理");
        yield return ("pos-operator", "操作工");
        yield return ("pos-warehouse-keeper", "仓管员");
        yield return ("pos-finance", "财务专员");
        yield return ("pos-hr", "人事专员");
    }

    /// <summary>
    /// Provisioning reconciles default role grants against durable provenance records: a recorded
    /// grant is never touched (revocations survive restarts), an unrecorded existing row is adopted,
    /// and a role that was provisioned before but lost a row keeps it removed.
    /// </summary>
    private async Task ReconcileRoleGrantsAsync(
        SubjectRef subject,
        TenantId tenantId,
        IEnumerable<string> permissionNames,
        CancellationToken cancellationToken)
    {
        var tenantKey = tenantId.RequireValue();
        var existingRows = (await _grantRepository.GetListBySubjectAsync(subject, cancellationToken))
            .Where(grant => grant.Scope == PermissionGrantScope.Tenant
                && string.Equals(grant.TenantId, tenantKey, StringComparison.Ordinal))
            .ToList();
        var subjectPrefix = $"{GrantProvenancePrefix}{subject.Kind}|{subject.CanonicalKey}|";
        var previouslyProvisioned = existingRows.Count > 0 || await _hostDirectory.Context.SettingValues
            .AnyAsync(setting => setting.Name.StartsWith(subjectPrefix), cancellationToken);

        foreach (var permissionName in permissionNames)
        {
            var permission = new PermissionName(permissionName);
            var provenanceName = BuildGrantProvenanceName(subject, tenantId, permission);
            if (await _hostDirectory.Context.SettingValues.AnyAsync(setting => setting.Name == provenanceName, cancellationToken))
                continue;

            if (existingRows.Any(grant => string.Equals(grant.PermissionName, permissionName, StringComparison.Ordinal)))
            {
                AddProvenanceRecord(provenanceName, IssuedProvenanceValue);
                continue;
            }

            if (previouslyProvisioned)
            {
                AddProvenanceRecord(provenanceName, OperatorRemovedProvenanceValue);
                continue;
            }

            await _grantRepository.InsertAsync(
                new PermissionGrant(Guid.NewGuid(), permission, subject, PermissionGrantScope.Tenant, tenantId),
                cancellationToken);
            AddProvenanceRecord(provenanceName, IssuedProvenanceValue);
        }

        await _hostDirectory.Context.SaveChangesAsync(cancellationToken);
    }

    private static string BuildGrantProvenanceName(SubjectRef subject, TenantId tenantId, PermissionName permissionName)
        => $"{GrantProvenancePrefix}{subject.Kind}|{subject.CanonicalKey}|{PermissionGrantScope.Tenant}|{tenantId.RequireValue()}|{permissionName}";

    private void AddProvenanceRecord(string name, string value)
        => _hostDirectory.Context.SettingValues.Add(new SettingValue(
            Guid.NewGuid(), name, SettingScope.Global, string.Empty, value, false));

    private static IEnumerable<string> ProcurementApprovalPermissions()
    {
        yield return ErpPermissions.PurchaseRequisitions.Create;
        yield return ErpPermissions.PurchaseRequisitions.Get;
        yield return ErpPermissions.PurchaseRequisitions.Search;
        yield return ErpPermissions.PurchaseRequisitions.Update;
        yield return ErpPermissions.PurchaseRequisitions.Delete;
        yield return ErpPermissions.PurchaseRequisitions.Submit;
        yield return ErpPermissions.PurchaseRequisitions.Convert;
        yield return ErpPermissions.PurchaseOrders.Create;
        yield return ErpPermissions.PurchaseOrders.Get;
        yield return ErpPermissions.PurchaseOrders.Search;
        yield return ErpPermissions.PurchaseOrders.Update;
        yield return ErpPermissions.PurchaseOrders.Delete;
        yield return ErpPermissions.PurchaseOrders.Confirm;
        yield return ErpPermissions.PurchaseOrders.Close;
        yield return ErpPermissions.GoodsReceipts.Create;
        yield return ErpPermissions.GoodsReceipts.Get;
        yield return ErpPermissions.GoodsReceipts.Search;
        yield return ErpPermissions.GoodsReceipts.Update;
        yield return ErpPermissions.GoodsReceipts.Delete;
        yield return ErpPermissions.GoodsReceipts.Post;
        yield return ErpPermissions.StockBalances.Get;
        yield return ErpPermissions.StockBalances.Search;
        yield return ErpPermissions.StockTransactions.Get;
        yield return ErpPermissions.StockTransactions.Search;
        yield return ErpPermissions.StockTransfers.Create;
        yield return ErpPermissions.StockTransfers.Get;
        yield return ErpPermissions.StockTransfers.Search;
        yield return ErpPermissions.StockTransfers.Update;
        yield return ErpPermissions.StockTransfers.Delete;
        yield return ErpPermissions.StockTransfers.Post;
        yield return ErpPermissions.StockCounts.Create;
        yield return ErpPermissions.StockCounts.Get;
        yield return ErpPermissions.StockCounts.Search;
        yield return ErpPermissions.StockCounts.Update;
        yield return ErpPermissions.StockCounts.Delete;
        yield return ErpPermissions.StockCounts.Post;
        yield return ErpPermissions.HumanTasks.Get;
        yield return ErpPermissions.HumanTasks.Search;
        yield return ErpPermissions.HumanTasks.Complete;
    }
}