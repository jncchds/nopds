using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Nopds.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class Follows : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "follow_news",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    book_id = table.Column<long>(type: "bigint", nullable: false),
                    work = table.Column<long>(type: "bigint", nullable: false),
                    found_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    telegram_pending = table.Column<bool>(type: "boolean", nullable: false),
                    mail_pending = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_follow_news", x => x.id);
                    table.ForeignKey(
                        name: "fk_follow_news_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "follows",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<short>(type: "smallint", nullable: false),
                    key = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    checked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_follows", x => x.id);
                    table.ForeignKey(
                        name: "fk_follows_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "notice_settings",
                columns: table => new
                {
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    seen_up_to = table.Column<long>(type: "bigint", nullable: false),
                    lang = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: true),
                    telegram = table.Column<bool>(type: "boolean", nullable: false),
                    telegram_blocked = table.Column<bool>(type: "boolean", nullable: false),
                    telegram_sent_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    telegram_retry_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    telegram_failures = table.Column<int>(type: "integer", nullable: false),
                    mail = table.Column<bool>(type: "boolean", nullable: false),
                    mail_address = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: true),
                    mail_sent_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    mail_retry_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    mail_failures = table.Column<int>(type: "integer", nullable: false),
                    new_address = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: true),
                    code_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    code_expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    code_tries = table.Column<int>(type: "integer", nullable: false),
                    unsubscribe_token = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_notice_settings", x => x.user_id);
                    table.ForeignKey(
                        name: "fk_notice_settings_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "follow_known",
                columns: table => new
                {
                    follow_id = table.Column<long>(type: "bigint", nullable: false),
                    book_id = table.Column<long>(type: "bigint", nullable: false),
                    work = table.Column<long>(type: "bigint", nullable: false),
                    content_key = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    state = table.Column<short>(type: "smallint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_follow_known", x => new { x.follow_id, x.book_id, x.work });
                    table.ForeignKey(
                        name: "fk_follow_known_follows_follow_id",
                        column: x => x.follow_id,
                        principalTable: "follows",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_follow_news_user_id_book_id",
                table: "follow_news",
                columns: new[] { "user_id", "book_id" });

            migrationBuilder.CreateIndex(
                name: "ix_follow_news_user_id_work",
                table: "follow_news",
                columns: new[] { "user_id", "work" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_follows_kind_key",
                table: "follows",
                columns: new[] { "kind", "key" });

            migrationBuilder.CreateIndex(
                name: "ix_follows_user_id_kind_key",
                table: "follows",
                columns: new[] { "user_id", "kind", "key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_notice_settings_unsubscribe_token",
                table: "notice_settings",
                column: "unsubscribe_token",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "follow_known");

            migrationBuilder.DropTable(
                name: "follow_news");

            migrationBuilder.DropTable(
                name: "notice_settings");

            migrationBuilder.DropTable(
                name: "follows");
        }
    }
}
