using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Domain.Permission;
using CrestCreates.Domain.AuditLog;
using CrestCreates.Domain.Settings;
using CrestCreates.Domain.Features;
using CrestCreates.Data.EFCore;
using CrestCreates.Data.EFCore.Extensions;
using CrestCreates.Data.EFCore.ValueConverters;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.Configuration;
using Npgsql;
using SaaSHelpdesk.Domain.Entities;

namespace SaaSHelpdesk.EntityFrameworkCore;

[UnconditionalSuppressMessage("Trimming", "IL2026:Members annotated with 'RequiresUnreferencedCodeAttribute' require dynamic access otherwise can break functionality when trimming application code", Justification = "EF Core DbContext is not fully trim-compatible")]
public class HelpdeskDbContext : DbContext, ILegacyDatabaseMigrationBaseline
{
    public HelpdeskDbContext(DbContextOptions<HelpdeskDbContext> options) : base(options)
    {
    }

    public async Task ApplyAsync(DbContext dbContext, CancellationToken cancellationToken = default)
    {
        var connection = dbContext.Database.GetDbConnection();
        var openedConnection = connection.State != System.Data.ConnectionState.Open;
        try
        {
            if (openedConnection)
            {
                await connection.OpenAsync(cancellationToken);
            }
        }
        catch (Npgsql.PostgresException exception) when (exception.SqlState == Npgsql.PostgresErrorCodes.InvalidCatalogName)
        {
            return;
        }

        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT pg_advisory_xact_lock(hashtext('HelpdeskDbContext.Migrations.V1'))";
        await command.ExecuteNonQueryAsync(cancellationToken);
        command.CommandText = """
            SELECT table_name, column_name
            FROM information_schema.columns
            WHERE table_schema = ANY(current_schemas(false));
            """;
        var actualColumns = new HashSet<(string Table, string Column)>();
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                actualColumns.Add((reader.GetString(0), reader.GetString(1)));
            }
        }

        var requiredColumns = dbContext.Model.GetEntityTypes()
            .Where(entity => entity.GetTableName() is not null)
            .SelectMany(entity => entity.GetProperties().Select(property =>
                (entity.GetTableName()!, property.GetColumnName(StoreObjectIdentifier.Table(entity.GetTableName()!, entity.GetSchema()))!)))
            // 后置迁移新增的列不参与初始基线完整度判定，其存在性逐迁移单独 stamp。
            .Where(column => column.Item1 != "Tenants" || column.Item2 != "DatabaseTargetKey")
            .Where(column => column.Item1 != "PermissionGrants" || column.Item2 != "ExpiresAt")
            .ToArray();
        var missingColumns = requiredColumns
            .Distinct()
            .Where(column => !actualColumns.Contains(column))
            .Select(column => $"{column.Item1}.{column.Item2}")
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

        command.CommandText = """
            SELECT tc.table_name, tc.constraint_name, tc.constraint_type
            FROM information_schema.table_constraints tc
            WHERE tc.table_schema = ANY(current_schemas(false));
            """;
        var primaryKeys = new HashSet<(string Table, string Constraint)>();
        var foreignKeys = new HashSet<string>(StringComparer.Ordinal);
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                if (reader.GetString(2) == "PRIMARY KEY")
                {
                    primaryKeys.Add((reader.GetString(0), reader.GetString(1)));
                }
                else if (reader.GetString(2) == "FOREIGN KEY")
                {
                    foreignKeys.Add($"{reader.GetString(0)}|{reader.GetString(1)}");
                }
            }
        }

        var requiredUniqueIndexes = dbContext.Model.GetEntityTypes()
            .Where(entity => entity.GetTableName() is not null)
            .SelectMany(entity => entity.GetIndexes()
                .Where(index => index.IsUnique)
                .Where(index => entity.GetTableName() != "Tenants" ||
                                index.GetDatabaseName() != "IX_Tenants_DatabaseTargetKey")
                .Select(index =>
                {
                    var table = StoreObjectIdentifier.Table(entity.GetTableName()!, entity.GetSchema());
                    var columns = index.Properties
                        .Select(property => property.GetColumnName(table)!)
                        .ToArray();
                    var filter = index.GetFilter() ?? string.Empty;
                    var indexName = index.GetDatabaseName();
                    return (
                        Name: indexName,
                        Key: $"{entity.GetTableName()}|{indexName}|{string.Join(',', columns)}|{filter}",
                        ColumnCount: columns.Length);
                }))
            .DistinctBy(index => index.Key)
            .ToArray();

        command.Parameters.Clear();
        command.CommandText = """
            SELECT t.relname, ix.relname, pg_get_expr(i.indpred, i.indrelid),
                   i.indnkeyatts,
                   (SELECT count(*) FROM unnest(i.indkey[:i.indnkeyatts]) AS k WHERE k = 0),
                   COALESCE((
                       SELECT array_agg(a.attname::text ORDER BY k.ord)
                       FROM unnest(i.indkey[:i.indnkeyatts]) WITH ORDINALITY AS k(attnum, ord)
                       JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum
                       WHERE k.attnum > 0), '{}')
            FROM pg_index i
            JOIN pg_class t ON t.oid = i.indrelid
            JOIN pg_namespace n ON n.oid = t.relnamespace
            JOIN pg_class ix ON ix.oid = i.indexrelid
            WHERE n.nspname = ANY(current_schemas(false))
              AND i.indisunique
              AND i.indisvalid
              AND ix.relname = ANY(@requiredUniqueIndexNames);
            """;
        var requiredIndexNames = new NpgsqlParameter(
            "requiredUniqueIndexNames",
            requiredUniqueIndexes.Select(index => index.Name).Distinct().ToArray());
        command.Parameters.Add(requiredIndexNames);
        var uniqueIndexes = new HashSet<string>(StringComparer.Ordinal);
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                var indexName = reader.GetString(1);
                var keyCount = reader.GetInt32(3);
                if (reader.GetInt32(4) != 0)
                {
                    continue;
                }

                var required = requiredUniqueIndexes
                    .Where(candidate => candidate.Name == indexName)
                    .ToArray();
                if (required.Length == 0 || !required.Any(candidate => candidate.ColumnCount == keyCount))
                {
                    continue;
                }

                var columns = reader.GetFieldValue<string[]>(5);
                var filter = reader.IsDBNull(2) ? string.Empty : reader.GetString(2);
                uniqueIndexes.Add($"{reader.GetString(0)}|{indexName}|{string.Join(',', columns)}|{filter}");
            }
        }

        var requiredPrimaryKeys = dbContext.Model.GetEntityTypes()
            .Where(entity => entity.GetTableName() is not null)
            .Select(entity => (entity.GetTableName()!, entity.FindPrimaryKey()!.GetName()!))
            .Distinct()
            .ToArray();
        var requiredForeignKeys = dbContext.Model.GetEntityTypes()
            .Where(entity => entity.GetTableName() is not null)
            .SelectMany(entity => entity.GetForeignKeys())
            .Select(foreignKey => $"{foreignKey.DeclaringEntityType.GetTableName()}|{foreignKey.GetConstraintName()}")
            .Distinct()
            .ToArray();
        var missingUniqueIndexes = requiredUniqueIndexes
            .Where(index => !uniqueIndexes.Contains(index.Key))
            .Select(index => index.Name)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        var missingPrimaryKeys = requiredPrimaryKeys
            .Where(key => !primaryKeys.Contains(key))
            .Select(key => key.Item1)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        var missingForeignKeys = requiredForeignKeys
            .Where(key => !foreignKeys.Contains(key))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        var initialTablesComplete = missingColumns.Length == 0 &&
                                    missingPrimaryKeys.Length == 0 &&
                                    missingForeignKeys.Length == 0 &&
                                    missingUniqueIndexes.Length == 0;

        command.CommandText = """
            SELECT
                EXISTS (
                    SELECT 1 FROM information_schema.columns
                    WHERE table_schema = ANY(current_schemas(false))
                      AND table_name = 'Tenants'
                      AND column_name = 'DatabaseTargetKey'
                ),
                EXISTS (
                    SELECT 1
                    FROM pg_index i
                    JOIN pg_class t ON t.oid = i.indrelid
                    JOIN pg_namespace n ON n.oid = t.relnamespace
                    WHERE n.nspname = ANY(current_schemas(false))
                      AND t.relname = 'Tenants'
                      AND i.indexrelid = to_regclass('"IX_Tenants_DatabaseTargetKey"')
                      AND i.indisunique
                      AND i.indisvalid
                      AND i.indpred IS NOT NULL
                      AND i.indnatts = 1
                      AND i.indnkeyatts = 1
                      AND pg_get_expr(i.indpred, i.indrelid) = '("DatabaseTargetKey" IS NOT NULL)'
                      AND (SELECT array_agg(a.attname::text ORDER BY k.ord)
                           FROM unnest(i.indkey) WITH ORDINALITY AS k(attnum, ord)
                           JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum) = ARRAY['DatabaseTargetKey']
                )
            """;

        var hasTargetKey = false;
        var hasTargetKeyIndex = false;
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            if (!await reader.ReadAsync(cancellationToken))
            {
                throw new InvalidOperationException("The Helpdesk database schema could not be inspected.");
            }

            hasTargetKey = reader.GetBoolean(0);
            hasTargetKeyIndex = reader.GetBoolean(1);
        }

        if (hasTargetKey != hasTargetKeyIndex)
        {
            throw new InvalidOperationException(
                "The existing Helpdesk schema has an incomplete or non-canonical Tenants.DatabaseTargetKey index; repair it before startup.");
        }

        var hasExpiresAtColumn = actualColumns.Contains(("PermissionGrants", "ExpiresAt"));
        var hasLegacyPermissionsTable = actualColumns.Any(column => column.Table == "Permissions");

        if (initialTablesComplete && !await HasAppliedMigrationAsync(connection, transaction, cancellationToken))
        {
            command.CommandText = """
                CREATE TABLE IF NOT EXISTS "__EFMigrationsHistory" (
                    "MigrationId" character varying(150) NOT NULL,
                    "ProductVersion" character varying(64) NOT NULL,
                    CONSTRAINT "PK___EFMigrationsHistory" PRIMARY KEY ("MigrationId")
                )
                """;
            await command.ExecuteNonQueryAsync(cancellationToken);

            var version = GetType().Assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";
            var stampedMigrations = new List<string> { "20261127084112_InitialCreate" };
            if (hasTargetKey && hasTargetKeyIndex)
            {
                stampedMigrations.Add("20261127084240_AddTenantDatabaseTargetKey");
            }

            if (hasExpiresAtColumn)
            {
                stampedMigrations.Add("20261202071909_AddPermissionGrantExpiresAt");
            }

            if (!hasLegacyPermissionsTable)
            {
                stampedMigrations.Add("20261202081002_RemoveLegacyPermissionsTable");
            }

            command.CommandText = """
                INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
                VALUES (@migrationId, @version)
                ON CONFLICT ("MigrationId") DO NOTHING
                """;
            foreach (var migrationId in stampedMigrations)
            {
                command.Parameters.Clear();
                command.Parameters.Add(new NpgsqlParameter("migrationId", migrationId));
                command.Parameters.Add(new NpgsqlParameter("version", version));
                await command.ExecuteNonQueryAsync(cancellationToken);
            }
        }

        await transaction.CommitAsync(cancellationToken);
        if (openedConnection)
        {
            await connection.CloseAsync();
        }
    }

    private static async Task<bool> HasAppliedMigrationAsync(
        System.Data.Common.DbConnection connection,
        System.Data.Common.DbTransaction transaction,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT to_regclass('\"__EFMigrationsHistory\"') IS NOT NULL";
        if (!Convert.ToBoolean(await command.ExecuteScalarAsync(cancellationToken) ?? false))
        {
            return false;
        }

        command.CommandText = """
            SELECT EXISTS (
                SELECT 1 FROM "__EFMigrationsHistory"
                WHERE "MigrationId" = '20261127084112_InitialCreate'
            )
            """;
        return Convert.ToBoolean(await command.ExecuteScalarAsync(cancellationToken) ?? false);
    }

    // Business entity DbSets
    public DbSet<Ticket> Tickets { get; set; } = null!;
    public DbSet<TicketMessage> TicketMessages { get; set; } = null!;
    public DbSet<TicketAttachment> TicketAttachments { get; set; } = null!;
    public DbSet<Customer> Customers { get; set; } = null!;
    public DbSet<Category> Categories { get; set; } = null!;
    public DbSet<KnowledgeBaseArticle> KnowledgeBaseArticles { get; set; } = null!;
    public DbSet<SLAPolicy> SLAPolicies { get; set; } = null!;
    public DbSet<TicketHistory> TicketHistories { get; set; } = null!;

    // Framework entity DbSets
    public DbSet<PermissionGrant> PermissionGrants { get; set; } = null!;
    public DbSet<User> Users { get; set; } = null!;
    public DbSet<Role> Roles { get; set; } = null!;
    public DbSet<UserRole> UserRoles { get; set; } = null!;
    public DbSet<RefreshToken> RefreshTokens { get; set; } = null!;
    public DbSet<IdentitySecurityLog> IdentitySecurityLogs { get; set; } = null!;
    public DbSet<AuditLog> AuditLogs { get; set; } = null!;
    public DbSet<Tenant> Tenants { get; set; } = null!;
    public DbSet<TenantConnectionString> TenantConnectionStrings { get; set; } = null!;
    public DbSet<CrestCreates.Domain.Settings.SettingValue> SettingValues { get; set; } = null!;
    public DbSet<CrestCreates.Domain.Features.FeatureValue> FeatureValues { get; set; } = null!;
    public DbSet<TenantInitializationRecord> TenantInitializationRecords { get; set; } = null!;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // Business entity configurations
        modelBuilder.Entity<Ticket>(b =>
        {
            b.ToTable("Tickets");
            b.HasKey(t => t.Id);
            b.Property(t => t.Title).HasMaxLength(200).IsRequired();
            b.Property(t => t.Description).HasColumnType("text").IsRequired();
            b.Property(t => t.Status).HasConversion<string>().HasMaxLength(50);
            b.Property(t => t.Priority).HasConversion<string>().HasMaxLength(50);
            b.Property(t => t.Type).HasConversion<string>().HasMaxLength(50);
            b.Property(t => t.CustomerId).IsRequired();
            b.HasOne(t => t.Customer).WithMany(c => c.Tickets).HasForeignKey(t => t.CustomerId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne(t => t.Category).WithMany().HasForeignKey(t => t.CategoryId).OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<TicketMessage>(b =>
        {
            b.ToTable("TicketMessages");
            b.HasKey(m => m.Id);
            b.Property(m => m.Content).HasColumnType("text").IsRequired();
            b.Property(m => m.SenderType).HasConversion<string>().HasMaxLength(50);
            b.HasOne(m => m.Ticket).WithMany(t => t.Messages).HasForeignKey(m => m.TicketId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<TicketAttachment>(b =>
        {
            b.ToTable("TicketAttachments");
            b.HasKey(a => a.Id);
            b.Property(a => a.FileName).HasMaxLength(255).IsRequired();
            b.Property(a => a.ContentType).HasMaxLength(100).IsRequired();
            b.Property(a => a.FileHash).HasMaxLength(64).IsRequired();
        });

        modelBuilder.Entity<Customer>(b =>
        {
            b.ToTable("Customers");
            b.HasKey(c => c.Id);
            b.Property(c => c.Name).HasMaxLength(100).IsRequired();
            b.Property(c => c.Email).HasMaxLength(256).IsRequired();
            b.Property(c => c.Phone).HasMaxLength(20);
            b.Property(c => c.Company).HasMaxLength(200);
            b.HasIndex(c => new { c.TenantId, c.Email }).IsUnique();
        });

        modelBuilder.Entity<Category>(b =>
        {
            b.ToTable("Categories");
            b.HasKey(c => c.Id);
            b.Property(c => c.Name).HasMaxLength(50).IsRequired();
            b.HasOne(c => c.Parent).WithMany(c => c.Children).HasForeignKey(c => c.ParentId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<KnowledgeBaseArticle>(b =>
        {
            b.ToTable("KnowledgeBaseArticles");
            b.HasKey(a => a.Id);
            b.Property(a => a.Title).HasMaxLength(200).IsRequired();
            b.Property(a => a.Content).HasColumnType("text").IsRequired();
            b.Property(a => a.Tags).HasMaxLength(500);
        });

        modelBuilder.Entity<SLAPolicy>(b =>
        {
            b.ToTable("SLAPolicies");
            b.HasKey(s => s.Id);
            b.Property(s => s.Name).HasMaxLength(100).IsRequired();
        });

        modelBuilder.Entity<TicketHistory>(b =>
        {
            b.ToTable("TicketHistories");
            b.HasKey(h => h.Id);
            b.Property(h => h.ChangeType).HasConversion<string>().HasMaxLength(50);
            b.HasOne(h => h.Ticket).WithMany(t => t.History).HasForeignKey(h => h.TicketId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AuditLog>(entity =>
        {
            entity.ToTable("AuditLogs");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.Duration).IsRequired();
            entity.Property(e => e.ExecutionTime).IsRequired();
            entity.Property(e => e.TraceId).HasMaxLength(128);
            entity.Property(e => e.UserId).HasMaxLength(64);
            entity.Property(e => e.UserName).HasMaxLength(128);
            entity.Property(e => e.TenantId).HasMaxLength(64);
            entity.Property(e => e.ClientIpAddress).HasMaxLength(64);
            entity.Property(e => e.HttpMethod).HasMaxLength(16);
            entity.Property(e => e.Url).HasMaxLength(2048);
            entity.Property(e => e.ServiceName).HasMaxLength(256);
            entity.Property(e => e.MethodName).HasMaxLength(256);
            entity.Property(e => e.Parameters).HasMaxLength(-1);
            entity.Property(e => e.ReturnValue).HasMaxLength(-1);
            entity.Property(e => e.ExceptionMessage).HasMaxLength(4096);
            entity.Property(e => e.ExceptionStackTrace).HasMaxLength(-1);
            entity.Property(e => e.Status).IsRequired();
            entity.Property(e => e.CreationTime).IsRequired();
            entity.Property(e => e.ExtraProperties)
                .HasConversion<DictionaryToJsonValueConverter>();
        });

        modelBuilder.Entity<Tenant>(entity =>
        {
            entity.Property<string>("DatabaseTargetKey").HasMaxLength(1024);
            entity.HasIndex("DatabaseTargetKey").IsUnique()
                .HasFilter("\"DatabaseTargetKey\" IS NOT NULL");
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

        // Configure concurrency stamp
        modelBuilder.ConfigureConcurrencyStamp();
    }
}
