using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EnterpriseManagement.EntityFrameworkCore.TenantSchema.Migrations;

/// <inheritdoc />
public partial class _20261212100900_AddCustomerDataScope : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "OrganizationUnitId",
            table: "Customers",
            type: "character varying(128)",
            maxLength: 128,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "OwnerUserId",
            table: "Customers",
            type: "character varying(64)",
            maxLength: 64,
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "OrganizationUnitId",
            table: "Customers");

        migrationBuilder.DropColumn(
            name: "OwnerUserId",
            table: "Customers");
    }
}
