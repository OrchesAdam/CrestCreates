using System.Diagnostics.CodeAnalysis;
using CrestCreates.Domain.AuditLog;
using CrestCreates.Domain.Features;
using CrestCreates.Domain.Permission;
using CrestCreates.Domain.Settings;
using CrestCreates.Data.EFCore.Extensions;
using CrestCreates.Data.EFCore.ValueConverters;
using EnterpriseManagement.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace EnterpriseManagement.EntityFrameworkCore;

[UnconditionalSuppressMessage("Trimming", "IL2026:Members annotated with 'RequiresUnreferencedCodeAttribute' require dynamic access otherwise can break functionality when trimming application code", Justification = "EF Core DbContext is not fully trim-compatible")]
public class EnterpriseManagementDbContext : DbContext
{
    public EnterpriseManagementDbContext(DbContextOptions<EnterpriseManagementDbContext> options) : base(options) { }

    // MasterData
    public DbSet<Material> Materials { get; set; } = null!;
    public DbSet<MaterialCategory> MaterialCategories { get; set; } = null!;
    public DbSet<UnitOfMeasure> UnitsOfMeasure { get; set; } = null!;
    public DbSet<Warehouse> Warehouses { get; set; } = null!;
    public DbSet<StorageLocation> StorageLocations { get; set; } = null!;
    public DbSet<Supplier> Suppliers { get; set; } = null!;
    public DbSet<Customer> Customers { get; set; } = null!;
    public DbSet<Bom> Boms { get; set; } = null!;
    public DbSet<BomLine> BomLines { get; set; } = null!;

    // Procurement
    public DbSet<PurchaseRequisition> PurchaseRequisitions { get; set; } = null!;
    public DbSet<PurchaseRequisitionLine> PurchaseRequisitionLines { get; set; } = null!;
    public DbSet<PurchaseOrder> PurchaseOrders { get; set; } = null!;
    public DbSet<PurchaseOrderLine> PurchaseOrderLines { get; set; } = null!;
    public DbSet<GoodsReceipt> GoodsReceipts { get; set; } = null!;
    public DbSet<GoodsReceiptLine> GoodsReceiptLines { get; set; } = null!;

    // Inventory
    public DbSet<StockBalance> StockBalances { get; set; } = null!;
    public DbSet<StockTransaction> StockTransactions { get; set; } = null!;
    public DbSet<StockTransfer> StockTransfers { get; set; } = null!;
    public DbSet<StockTransferLine> StockTransferLines { get; set; } = null!;
    public DbSet<StockCount> StockCounts { get; set; } = null!;
    public DbSet<StockCountLine> StockCountLines { get; set; } = null!;
    public DbSet<IntegrationEventInbox> IntegrationEventInboxes { get; set; } = null!;

    public DbSet<SalesOrder> SalesOrders { get; set; } = null!;
    public DbSet<SalesOrderLine> SalesOrderLines { get; set; } = null!;
    public DbSet<SalesShipment> SalesShipments { get; set; } = null!;
    public DbSet<SalesShipmentLine> SalesShipmentLines { get; set; } = null!;
    public DbSet<WorkOrder> WorkOrders { get; set; } = null!;
    public DbSet<WorkOrderMaterial> WorkOrderMaterials { get; set; } = null!;
    public DbSet<WorkOrderReport> WorkOrderReports { get; set; } = null!;
    public DbSet<ArApLedger> ArApLedgers { get; set; } = null!;
    public DbSet<SettlementRecord> SettlementRecords { get; set; } = null!;

    // Framework
    public DbSet<PermissionGrant> PermissionGrants { get; set; } = null!;
    public DbSet<ResourceAclEntry> ResourceAclEntries { get; set; } = null!;
    public DbSet<User> Users { get; set; } = null!;
    public DbSet<Role> Roles { get; set; } = null!;
    public DbSet<UserRole> UserRoles { get; set; } = null!;
    public DbSet<RefreshToken> RefreshTokens { get; set; } = null!;
    public DbSet<IdentitySecurityLog> IdentitySecurityLogs { get; set; } = null!;
    public DbSet<AuditLog> AuditLogs { get; set; } = null!;
    public DbSet<Tenant> Tenants { get; set; } = null!;
    public DbSet<TenantConnectionString> TenantConnectionStrings { get; set; } = null!;
    public DbSet<SettingValue> SettingValues { get; set; } = null!;
    public DbSet<FeatureValue> FeatureValues { get; set; } = null!;
    public DbSet<TenantInitializationRecord> TenantInitializationRecords { get; set; } = null!;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        ErpBusinessModelConfiguration.Configure(modelBuilder);

        modelBuilder.Entity<PermissionGrant>(entity =>
        {
            entity.ToTable("PermissionGrants");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.PermissionName).IsRequired().HasMaxLength(256);
            entity.Property(e => e.ProviderType).HasConversion<int>().IsRequired();
            entity.Property(e => e.ProviderKey).IsRequired().HasMaxLength(128);
            entity.Property(e => e.Scope).HasConversion<int>().IsRequired();
            entity.Property(e => e.TenantId).HasMaxLength(64);
            entity.Property(e => e.ExpiresAt);
            entity.HasIndex(e => new { e.PermissionName, e.ProviderType, e.ProviderKey, e.Scope, e.TenantId }).IsUnique();
        });

        modelBuilder.Entity<ResourceAclEntry>(entity =>
        {
            entity.ToTable("ResourceAclEntries");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.TenantId).IsRequired().HasMaxLength(64);
            entity.Property(e => e.ResourceType).IsRequired().HasMaxLength(256);
            entity.Property(e => e.ResourceId).IsRequired().HasMaxLength(256);
            entity.Property(e => e.PermissionName).IsRequired().HasMaxLength(256);
            entity.Property(e => e.SubjectKind).HasConversion<int>().IsRequired();
            entity.Property(e => e.SubjectKey).IsRequired().HasMaxLength(128);
            entity.Property(e => e.Effect).HasConversion<int>().IsRequired();
            entity.HasIndex(e => new
            {
                e.TenantId,
                e.ResourceType,
                e.ResourceId,
                e.PermissionName,
                e.SubjectKind,
                e.SubjectKey
            }).IsUnique();
        });

        modelBuilder.Entity<User>(entity =>
        {
            entity.ToTable("Users");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.UserName).IsRequired().HasMaxLength(64);
            entity.Property(e => e.Email).IsRequired().HasMaxLength(256);
            entity.Property(e => e.PasswordHash).HasMaxLength(512);
            entity.Property(e => e.Phone).HasMaxLength(32);
            entity.Property(e => e.TenantId).IsRequired().HasMaxLength(64);
            entity.Property(e => e.IsActive).IsRequired();
            entity.Property(e => e.IsSuperAdmin).IsRequired();
            entity.Property(e => e.AccessFailedCount).IsRequired();
            entity.Property(e => e.LockoutEnabled).IsRequired();
            entity.Property(e => e.CreationTime).IsRequired();
            entity.HasIndex(e => new { e.TenantId, e.UserName }).IsUnique();
            entity.HasIndex(e => new { e.TenantId, e.Email }).IsUnique();
        });

        modelBuilder.Entity<Role>(entity =>
        {
            entity.ToTable("Roles");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.Name).IsRequired().HasMaxLength(64);
            entity.Property(e => e.DisplayName).HasMaxLength(128);
            entity.Property(e => e.TenantId).IsRequired().HasMaxLength(64);
            entity.Property(e => e.IsActive).IsRequired();
            entity.Property(e => e.DataScope).HasConversion<int>().IsRequired();
            entity.Property(e => e.CreationTime).IsRequired();
            entity.HasIndex(e => new { e.TenantId, e.Name }).IsUnique();
        });

        modelBuilder.Entity<UserRole>(entity =>
        {
            entity.ToTable("UserRoles");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.UserId).IsRequired();
            entity.Property(e => e.RoleId).IsRequired();
            entity.Property(e => e.TenantId).HasMaxLength(64);
            entity.HasIndex(e => new { e.UserId, e.RoleId, e.TenantId }).IsUnique();
        });

        modelBuilder.Entity<RefreshToken>(entity =>
        {
            entity.ToTable("RefreshTokens");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.UserId).IsRequired();
            entity.Property(e => e.Token).IsRequired().HasMaxLength(256);
            entity.Property(e => e.TenantId).HasMaxLength(64);
            entity.Property(e => e.CreationTime).IsRequired();
            entity.Property(e => e.ExpirationTime).IsRequired();
            entity.HasIndex(e => e.Token).IsUnique();
            entity.HasIndex(e => new { e.UserId, e.RevokedTime, e.ExpirationTime });
        });

        modelBuilder.Entity<IdentitySecurityLog>(entity =>
        {
            entity.ToTable("IdentitySecurityLogs");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.UserName).HasMaxLength(64);
            entity.Property(e => e.TenantId).HasMaxLength(64);
            entity.Property(e => e.Action).IsRequired().HasMaxLength(64);
            entity.Property(e => e.Detail).HasMaxLength(1024);
            entity.Property(e => e.ClientIpAddress).HasMaxLength(64);
            entity.Property(e => e.CreationTime).IsRequired();
            entity.HasIndex(e => new { e.UserId, e.CreationTime });
        });

        modelBuilder.Entity<Tenant>(entity =>
        {
            entity.ToTable("Tenants");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.Name).IsRequired().HasMaxLength(64);
            entity.Property(e => e.NormalizedName).IsRequired().HasMaxLength(64);
            entity.Property(e => e.DisplayName).HasMaxLength(128);
            entity.Property(e => e.IsActive).IsRequired();
            entity.Property(e => e.CreationTime).IsRequired();
            entity.HasIndex(e => e.NormalizedName).IsUnique();
            entity.HasMany(e => e.ConnectionStrings)
                .WithOne()
                .HasForeignKey(e => e.TenantId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<TenantConnectionString>(entity =>
        {
            entity.ToTable("TenantConnectionStrings");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.TenantId).IsRequired();
            entity.Property(e => e.Name).IsRequired().HasMaxLength(64);
            entity.Property(e => e.Value).IsRequired().HasMaxLength(2048);
            entity.HasIndex(e => new { e.TenantId, e.Name }).IsUnique();
        });

        modelBuilder.Entity<TenantInitializationRecord>(entity =>
        {
            entity.ToTable("TenantInitializationRecords");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.TenantId).IsRequired();
            entity.Property(e => e.AttemptNo).IsRequired();
            entity.Property(e => e.Status).HasConversion<int>().IsRequired();
            entity.Property(e => e.CurrentStep).HasMaxLength(128);
            entity.Property(e => e.StepResultsJson).IsRequired();
            entity.Property(e => e.Error).HasMaxLength(2048);
            entity.Property(e => e.StartedAt).IsRequired();
            entity.Property(e => e.CorrelationId).IsRequired().HasMaxLength(128);
            entity.HasIndex(e => new { e.TenantId, e.AttemptNo }).IsUnique();
        });

        modelBuilder.ConfigureConcurrencyStamp();
    }
}