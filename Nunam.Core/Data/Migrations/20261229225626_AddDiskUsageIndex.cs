using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Nunam.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddDiskUsageIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "ix_files_machine_id_path",
                table: "files",
                columns: new[] { "machine_id", "path" })
                .Annotation("Npgsql:IndexInclude", new[] { "size_bytes", "file_type", "extension", "id" })
                .Annotation("Relational:Collation", new[] { null, "C" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_files_machine_id_path",
                table: "files");
        }
    }
}
