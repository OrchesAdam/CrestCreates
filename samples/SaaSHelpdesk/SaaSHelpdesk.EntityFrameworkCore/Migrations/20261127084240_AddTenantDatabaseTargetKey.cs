using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SaaSHelpdesk.EntityFrameworkCore.Migrations
{
    /// <inheritdoc />
    public partial class AddTenantDatabaseTargetKey : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                ALTER TABLE "Tenants"
                ADD COLUMN IF NOT EXISTS "DatabaseTargetKey" character varying(1024);
                """);

            migrationBuilder.Sql("""
                DO $$
                BEGIN
                    IF to_regclass('"IX_Tenants_DatabaseTargetKey"') IS NOT NULL THEN
                        EXECUTE 'DROP INDEX "IX_Tenants_DatabaseTargetKey"';
                    END IF;
                END $$;
                """);

            migrationBuilder.Sql("""
                CREATE UNIQUE INDEX "IX_Tenants_DatabaseTargetKey"
                ON "Tenants" ("DatabaseTargetKey")
                WHERE "DatabaseTargetKey" IS NOT NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP INDEX IF EXISTS "IX_Tenants_DatabaseTargetKey";
                """);

            migrationBuilder.Sql("""
                ALTER TABLE "Tenants"
                DROP COLUMN IF EXISTS "DatabaseTargetKey";
                """);
        }
    }
}
