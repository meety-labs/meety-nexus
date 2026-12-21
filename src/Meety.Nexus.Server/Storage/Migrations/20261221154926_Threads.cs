using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Meety.Nexus.Server.Storage.Migrations
{
    /// <inheritdoc />
    public partial class Threads : Migration
    {
        private static readonly string[] ThreadAndSequence = ["thread_id", "sequence"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "last_reply_at",
                table: "messages",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "replies",
                table: "messages",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<Guid>(
                name: "thread_id",
                table: "messages",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_messages_thread_id_sequence",
                table: "messages",
                columns: ThreadAndSequence);

            migrationBuilder.AddCheckConstraint(
                name: "ck_messages_replies",
                table: "messages",
                sql: "replies >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "ck_messages_thread",
                table: "messages",
                sql: "thread_id IS NULL OR (thread_id <> id AND replies = 0)");

            migrationBuilder.AddForeignKey(
                name: "FK_messages_messages_thread_id",
                table: "messages",
                column: "thread_id",
                principalTable: "messages",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_messages_messages_thread_id",
                table: "messages");

            migrationBuilder.DropIndex(
                name: "IX_messages_thread_id_sequence",
                table: "messages");

            migrationBuilder.DropCheckConstraint(
                name: "ck_messages_replies",
                table: "messages");

            migrationBuilder.DropCheckConstraint(
                name: "ck_messages_thread",
                table: "messages");

            migrationBuilder.DropColumn(
                name: "last_reply_at",
                table: "messages");

            migrationBuilder.DropColumn(
                name: "replies",
                table: "messages");

            migrationBuilder.DropColumn(
                name: "thread_id",
                table: "messages");
        }
    }
}
