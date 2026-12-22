using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Meety.Nexus.Server.Storage.Migrations
{
    /// <inheritdoc />
    public partial class FileMaintenance : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "file_sweep",
                columns: table => new
                {
                    id = table.Column<short>(type: "smallint", nullable: false),
                    paused_since = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    swept_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    listed = table.Column<int>(type: "integer", nullable: false),
                    orphans = table.Column<int>(type: "integer", nullable: false),
                    moved = table.Column<int>(type: "integer", nullable: false),
                    tripped = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_file_sweep", x => x.id);
                    table.CheckConstraint("ck_file_sweep_one_row", "id = 1");
                });

            migrationBuilder.InsertData(
                table: "file_sweep",
                columns: new[] { "id", "listed", "moved", "orphans", "paused_since", "swept_at", "tripped" },
                values: new object[] { (short)1, 0, 0, 0, null, null, false });

            migrationBuilder.CreateIndex(
                name: "ix_attachments_verification",
                table: "attachments",
                column: "verified_at",
                filter: "state IN ('ready', 'lost')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "file_sweep");

            migrationBuilder.DropIndex(
                name: "ix_attachments_verification",
                table: "attachments");
        }
    }
}
