using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Meety.Nexus.Server.Storage.Migrations
{
    /// <inheritdoc />
    public partial class Conversations : Migration
    {
        private static readonly string[] AuthorAndRequest = ["author_id", "request_id"];
        private static readonly string[] ConversationAndChange = ["conversation_id", "changed_in"];
        private static readonly string[] ConversationAndSequence = ["conversation_id", "sequence"];
        private static readonly string[] ThreadAndSequence = ["thread_id", "sequence"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "conversations",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    name = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    pair_key = table.Column<string>(type: "character varying(73)", maxLength: 73, nullable: true),
                    history = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    last_sequence = table.Column<long>(type: "bigint", nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false),
                    active_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_conversations", x => x.id);
                    table.CheckConstraint("ck_conversations_direct_pair", "(kind = 'direct') = (pair_key IS NOT NULL) AND (kind = 'group' OR name IS NULL)");
                    table.CheckConstraint("ck_conversations_history", "history IN ('joined', 'all')");
                    table.CheckConstraint("ck_conversations_kind", "kind IN ('direct', 'group')");
                });

            migrationBuilder.CreateTable(
                name: "conversation_members",
                columns: table => new
                {
                    conversation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    role = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    joined_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    visible_after = table.Column<long>(type: "bigint", nullable: false),
                    read_up_to = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_conversation_members", x => new { x.conversation_id, x.user_id });
                    table.CheckConstraint("ck_conversation_members_role", "role IN ('member', 'owner')");
                    table.ForeignKey(
                        name: "FK_conversation_members_conversations_conversation_id",
                        column: x => x.conversation_id,
                        principalTable: "conversations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_conversation_members_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "messages",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    conversation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    sequence = table.Column<long>(type: "bigint", nullable: false),
                    author_id = table.Column<Guid>(type: "uuid", nullable: true),
                    request_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    text = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    edited_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    changed_in = table.Column<long>(type: "bigint", nullable: false),
                    thread_id = table.Column<Guid>(type: "uuid", nullable: true),
                    replies = table.Column<int>(type: "integer", nullable: false),
                    last_reply_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_messages", x => x.id);
                    table.CheckConstraint("ck_messages_kind", "kind IN ('text')");
                    table.CheckConstraint("ck_messages_replies", "replies >= 0");
                    table.CheckConstraint("ck_messages_sequence", "sequence > 0");
                    table.CheckConstraint("ck_messages_text_until_deleted", "(deleted_at IS NULL) = (text IS NOT NULL)");
                    table.CheckConstraint("ck_messages_thread", "thread_id IS NULL OR (thread_id <> id AND replies = 0)");
                    table.ForeignKey(
                        name: "FK_messages_conversations_conversation_id",
                        column: x => x.conversation_id,
                        principalTable: "conversations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_messages_messages_thread_id",
                        column: x => x.thread_id,
                        principalTable: "messages",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_messages_users_author_id",
                        column: x => x.author_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "IX_conversation_members_user_id",
                table: "conversation_members",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "IX_conversations_pair_key",
                table: "conversations",
                column: "pair_key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_messages_author_id_request_id",
                table: "messages",
                columns: AuthorAndRequest,
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_messages_conversation_id_changed_in",
                table: "messages",
                columns: ConversationAndChange);

            migrationBuilder.CreateIndex(
                name: "IX_messages_conversation_id_sequence",
                table: "messages",
                columns: ConversationAndSequence,
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_messages_thread_id_sequence",
                table: "messages",
                columns: ThreadAndSequence);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "conversation_members");

            migrationBuilder.DropTable(
                name: "messages");

            migrationBuilder.DropTable(
                name: "conversations");
        }
    }
}
