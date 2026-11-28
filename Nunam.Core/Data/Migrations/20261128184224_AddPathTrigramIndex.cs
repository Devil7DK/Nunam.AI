using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Nunam.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddPathTrigramIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // For path: filters in the search box (substring, wildcard and regex), which match the path
            // with / separators; the expression must stay the one SearchQuery uses.
            migrationBuilder.Sql("""
                CREATE INDEX ix_files_path_trgm ON files USING gin (replace(path, '\', '/') gin_trgm_ops);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP INDEX IF EXISTS ix_files_path_trgm;");
        }
    }
}
