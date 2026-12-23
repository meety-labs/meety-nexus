using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Meety.Nexus.Server.Storage.Migrations
{
    /// <inheritdoc />
    public partial class PhotoLocation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "removes_photo_location",
                table: "users",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.CreateTable(
                name: "installation_settings",
                columns: table => new
                {
                    id = table.Column<short>(type: "smallint", nullable: false),
                    new_users_remove_photo_location = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_installation_settings", x => x.id);
                    table.CheckConstraint("ck_installation_settings_one_row", "id = 1");
                });

            migrationBuilder.InsertData(
                table: "installation_settings",
                columns: new[] { "id", "new_users_remove_photo_location" },
                values: new object[] { (short)1, true });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "installation_settings");

            migrationBuilder.DropColumn(
                name: "removes_photo_location",
                table: "users");
        }
    }
}
