using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Nopds.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class ReadingProgressTimes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "progress_session",
                table: "reading_states",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "progress_updated_at",
                table: "reading_states",
                type: "timestamp with time zone",
                nullable: true);

            // Positions saved so far: the row was last touched by the save, or by opening the book after it.
            migrationBuilder.Sql("UPDATE reading_states SET progress_updated_at = last_opened_at WHERE location IS NOT NULL OR progress > 0");

            // The same percentage as KOReader's means KOReader saved last, and the web location beside it is outdated.
            migrationBuilder.Sql("""
                UPDATE reading_states r SET location = NULL, progress_updated_at = k.updated_at
                FROM books b JOIN koreader_progress k ON k.document = b.koreader_hash
                WHERE b.id = r.book_id AND k.user_id = r.user_id AND k.percentage = r.progress AND r.progress > 0
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "progress_session",
                table: "reading_states");

            migrationBuilder.DropColumn(
                name: "progress_updated_at",
                table: "reading_states");
        }
    }
}
