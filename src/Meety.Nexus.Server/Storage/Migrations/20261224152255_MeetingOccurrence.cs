using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Meety.Nexus.Server.Storage.Migrations
{
    /// <inheritdoc />
    public partial class MeetingOccurrence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_calls_link_while_ready",
                table: "calls");

            migrationBuilder.RenameColumn(
                name: "meeting_link",
                table: "calls",
                newName: "meeting_occurrence");

            // The column held encrypted links to meetings of the earlier contract; they name no occurrence.
            migrationBuilder.Sql("UPDATE calls SET meeting_occurrence = NULL;");

            migrationBuilder.AddCheckConstraint(
                name: "ck_calls_occurrence_only_while_ready",
                table: "calls",
                sql: "meeting_occurrence IS NULL OR state = 'ready'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_calls_occurrence_only_while_ready",
                table: "calls");

            migrationBuilder.RenameColumn(
                name: "meeting_occurrence",
                table: "calls",
                newName: "meeting_link");

            // An earlier Nexus cannot read this, and ends such calls as unreadable.
            migrationBuilder.Sql("UPDATE calls SET meeting_link = CASE WHEN state = 'ready' THEN 'unreadable' END;");

            migrationBuilder.AddCheckConstraint(
                name: "ck_calls_link_while_ready",
                table: "calls",
                sql: "(state = 'ready') = (meeting_link IS NOT NULL)");
        }
    }
}
