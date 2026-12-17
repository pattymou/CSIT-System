using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SIT.DepartmentSystem.Web.Migrations
{
    /// <inheritdoc />
    public partial class AddEquipmentExternalVisibility : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsVisibleToExternalUsers",
                table: "apparatus",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            // Only equipment already present in the DEV database at this migration
            // boundary is grandfathered in. New rows retain the database default false.
            migrationBuilder.Sql("""
                DO $$
                BEGIN
                    IF current_database() = 'sit_department_system_dev' THEN
                        UPDATE apparatus
                        SET "IsVisibleToExternalUsers" = TRUE
                        WHERE "ModuleCode" = 'equipment';
                    END IF;
                END $$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "IsVisibleToExternalUsers",
                table: "apparatus");
        }
    }
}
