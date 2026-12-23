using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Meety.Nexus.Server.Storage.Migrations
{
    /// <inheritdoc />
    public partial class RemovedAccounts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "removed_at",
                table: "users",
                type: "timestamp with time zone",
                nullable: true);

            // Messages whose author was deleted before deleted accounts stayed have no author; they get one deleted account for
            // all of them, as they cannot be told apart any more.
            migrationBuilder.Sql("""
                INSERT INTO users (id, login_name, login_key, display_name, disabled, shows_presence, revision, settings_version, created_at, removed_at)
                SELECT '00000000-0000-0000-0000-00000000d00d', '', 'removed:formerly', 'Removed user', true, false, 0, 0, now(), now()
                WHERE EXISTS (SELECT 1 FROM messages WHERE author_id IS NULL);
                UPDATE messages SET author_id = '00000000-0000-0000-0000-00000000d00d' WHERE author_id IS NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DELETE FROM users WHERE removed_at IS NOT NULL;");
            migrationBuilder.DropColumn(
                name: "removed_at",
                table: "users");
        }
    }
}
