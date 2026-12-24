using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Meety.Nexus.Server.Storage.Migrations
{
    /// <inheritdoc />
    public partial class CallPresence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_calls_end_reason",
                table: "calls");

            migrationBuilder.DropCheckConstraint(
                name: "ck_calls_open_until_deadline",
                table: "calls");

            migrationBuilder.AlterColumn<string>(
                name: "meeting_occurrence",
                table: "calls",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "text",
                oldNullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "caller_absent_since",
                table: "calls",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "caller_joined",
                table: "calls",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "caller_participant",
                table: "calls",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "recipient_absent_since",
                table: "calls",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "recipient_joined",
                table: "calls",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "recipient_participant",
                table: "calls",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "meeting_ends",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    reference = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    occurrence = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    next_attempt_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_meeting_ends", x => x.id);
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_calls_end_reason",
                table: "calls",
                sql: "end_reason IS NULL OR (state = 'ended' AND end_reason IN ('hungup', 'meetingover', 'timelimit', 'absent', 'other'))");

            migrationBuilder.AddCheckConstraint(
                name: "ck_calls_open_until_deadline",
                table: "calls",
                sql: "(deadline IS NULL OR state IN ('connecting', 'notified', 'ringing', 'provisioning', 'ready')) AND (deadline IS NOT NULL OR state IN ('ready') OR NOT (state IN ('connecting', 'notified', 'ringing', 'provisioning', 'ready'))) AND (state IN ('connecting', 'notified', 'ringing', 'provisioning', 'ready')) = (ended_at IS NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_calls_presence_only_while_ready",
                table: "calls",
                sql: "state = 'ready' OR (NOT caller_joined AND NOT recipient_joined AND caller_absent_since IS NULL AND recipient_absent_since IS NULL AND caller_participant IS NULL AND recipient_participant IS NULL)");

            migrationBuilder.CreateIndex(
                name: "IX_meeting_ends_next_attempt_at",
                table: "meeting_ends",
                column: "next_attempt_at");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "meeting_ends");

            migrationBuilder.DropCheckConstraint(
                name: "ck_calls_end_reason",
                table: "calls");

            migrationBuilder.DropCheckConstraint(
                name: "ck_calls_open_until_deadline",
                table: "calls");

            migrationBuilder.DropCheckConstraint(
                name: "ck_calls_presence_only_while_ready",
                table: "calls");

            migrationBuilder.DropColumn(
                name: "caller_absent_since",
                table: "calls");

            migrationBuilder.DropColumn(
                name: "caller_joined",
                table: "calls");

            migrationBuilder.DropColumn(
                name: "caller_participant",
                table: "calls");

            migrationBuilder.DropColumn(
                name: "recipient_absent_since",
                table: "calls");

            migrationBuilder.DropColumn(
                name: "recipient_joined",
                table: "calls");

            migrationBuilder.DropColumn(
                name: "recipient_participant",
                table: "calls");

            migrationBuilder.AlterColumn<string>(
                name: "meeting_occurrence",
                table: "calls",
                type: "text",
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(200)",
                oldMaxLength: 200,
                oldNullable: true);

            // An earlier Nexus knows neither reason nor calls without a time limit.
            migrationBuilder.Sql("UPDATE calls SET end_reason = 'other' WHERE end_reason = 'absent';");
            migrationBuilder.Sql("UPDATE calls SET deadline = now() WHERE state = 'ready' AND deadline IS NULL;");

            migrationBuilder.AddCheckConstraint(
                name: "ck_calls_end_reason",
                table: "calls",
                sql: "end_reason IS NULL OR (state = 'ended' AND end_reason IN ('hungup', 'meetingover', 'timelimit', 'other'))");

            migrationBuilder.AddCheckConstraint(
                name: "ck_calls_open_until_deadline",
                table: "calls",
                sql: "(state IN ('connecting', 'notified', 'ringing', 'provisioning', 'ready')) = (deadline IS NOT NULL) AND (state IN ('connecting', 'notified', 'ringing', 'provisioning', 'ready')) = (ended_at IS NULL)");
        }
    }
}
