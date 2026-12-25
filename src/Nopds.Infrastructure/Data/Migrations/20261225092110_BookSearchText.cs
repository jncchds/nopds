using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Nopds.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class BookSearchText : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "search_text",
                table: "books",
                type: "text",
                nullable: false,
                defaultValue: "");

            // Same as SearchWords.TextOf: words of title, authors and series, one space before each. Punctuation is listed
            // instead of [[:alnum:]], which knows no Cyrillic in databases created with the C locale.
            migrationBuilder.Sql(
                """
                UPDATE books b SET search_text = rtrim(regexp_replace(translate(
                    ' ' || b.search_title
                        || coalesce((SELECT string_agg(' ' || a.search_name, '' ORDER BY ba.position)
                                     FROM book_authors ba JOIN authors a ON a.id = ba.author_id WHERE ba.book_id = b.id), '')
                        || coalesce((SELECT string_agg(' ' || s.search_name, '' ORDER BY s.id)
                                     FROM book_series bs JOIN series s ON s.id = bs.series_id WHERE bs.book_id = b.id), ''),
                    '!"#$%&''()*+,-./:;<=>?@[\]^_`{|}~«»„“”‘’‚‹›–—―−…·•№©®™°§' || chr(160) || chr(173),
                    repeat(' ', 100)), ' +', ' ', 'g'));
                """);

            migrationBuilder.CreateIndex(
                name: "ix_books_search_text_trgm",
                table: "books",
                column: "search_text")
                .Annotation("Npgsql:IndexMethod", "gin")
                .Annotation("Npgsql:IndexOperators", new[] { "gin_trgm_ops" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_books_search_text_trgm",
                table: "books");

            migrationBuilder.DropColumn(
                name: "search_text",
                table: "books");
        }
    }
}
