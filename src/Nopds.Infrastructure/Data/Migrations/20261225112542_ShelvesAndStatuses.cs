using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Nopds.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class ShelvesAndStatuses : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "book_statuses",
                columns: table => new
                {
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    book_id = table.Column<long>(type: "bigint", nullable: false),
                    status = table.Column<short>(type: "smallint", nullable: false),
                    changed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    by_hand = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_book_statuses", x => new { x.user_id, x.book_id });
                    table.ForeignKey(
                        name: "fk_book_statuses_books_book_id",
                        column: x => x.book_id,
                        principalTable: "books",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_book_statuses_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "shelves",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    name_key = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    position = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_shelves", x => x.id);
                    table.ForeignKey(
                        name: "fk_shelves_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "shelf_books",
                columns: table => new
                {
                    shelf_id = table.Column<long>(type: "bigint", nullable: false),
                    book_id = table.Column<long>(type: "bigint", nullable: false),
                    added_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_shelf_books", x => new { x.shelf_id, x.book_id });
                    table.ForeignKey(
                        name: "fk_shelf_books_books_book_id",
                        column: x => x.book_id,
                        principalTable: "books",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_shelf_books_shelves_shelf_id",
                        column: x => x.shelf_id,
                        principalTable: "shelves",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_book_statuses_book_id",
                table: "book_statuses",
                column: "book_id");

            migrationBuilder.CreateIndex(
                name: "ix_book_statuses_user_id_status_changed_at",
                table: "book_statuses",
                columns: new[] { "user_id", "status", "changed_at" });

            migrationBuilder.CreateIndex(
                name: "ix_shelf_books_book_id",
                table: "shelf_books",
                column: "book_id");

            migrationBuilder.CreateIndex(
                name: "ix_shelves_user_id_name_key",
                table: "shelves",
                columns: new[] { "user_id", "name_key" },
                unique: true);

            // The old web reader saved a position as soon as a book was opened, about the first page, so a web position under
            // 1 % says nothing unless the new reader saved it (it has a session). KOReader's positions have no web location.
            migrationBuilder.Sql("""
                INSERT INTO book_statuses (user_id, book_id, status, changed_at, by_hand)
                SELECT user_id, book_id, CASE WHEN finished THEN 3 ELSE 2 END, COALESCE(progress_updated_at, last_opened_at), FALSE
                FROM reading_states
                WHERE finished OR progress >= 0.01 OR (progress > 0 AND (location IS NULL OR progress_session IS NOT NULL))
                """);

            // From now on "finished" describes the position; KOReader used to leave it set after going back.
            migrationBuilder.Sql("UPDATE reading_states SET finished = FALSE WHERE finished AND location IS NULL AND progress > 0 AND progress < 0.999");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "book_statuses");

            migrationBuilder.DropTable(
                name: "shelf_books");

            migrationBuilder.DropTable(
                name: "shelves");
        }
    }
}
