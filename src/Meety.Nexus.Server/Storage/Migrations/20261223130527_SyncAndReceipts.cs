using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Meety.Nexus.Server.Storage.Migrations
{
    /// <inheritdoc />
    public partial class SyncAndReceipts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "content_revision",
                table: "messages",
                type: "bigint",
                nullable: false,
                defaultValue: 1L);

            migrationBuilder.AddColumn<byte[]>(
                name: "request_hash",
                table: "messages",
                type: "bytea",
                maxLength: 32,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "content_revision",
                table: "messages");

            migrationBuilder.DropColumn(
                name: "request_hash",
                table: "messages");
        }
    }
}
