using Microsoft.EntityFrameworkCore.Migrations;
using Pgvector;

#nullable disable

namespace Nunam.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddImageEmbeddings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Vector>(
                name: "image_embedding",
                table: "files",
                type: "vector(768)",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_files_image_embedding",
                table: "files",
                column: "image_embedding")
                .Annotation("Npgsql:IndexMethod", "hnsw")
                .Annotation("Npgsql:IndexOperators", new[] { "vector_cosine_ops" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_files_image_embedding",
                table: "files");

            migrationBuilder.DropColumn(
                name: "image_embedding",
                table: "files");
        }
    }
}
