using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Nopds.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class BookParserVersion : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<short>(
                name: "parser_version",
                table: "books",
                type: "smallint",
                nullable: false,
                defaultValue: (short)0);

            // PDFs had no covers until now, so nothing is known about them; feeds leave out covers marked as missing.
            migrationBuilder.Sql("UPDATE books SET cover = 0 WHERE format = 'pdf' AND cover = 1;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "parser_version",
                table: "books");
        }
    }
}
