using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Nunam.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddImageSafety : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "safety",
                table: "files",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<float>(
                name: "safety_score",
                table: "files",
                type: "real",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "safety_source",
                table: "files",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string[]>(
                name: "exclude_patterns",
                table: "describe_providers",
                type: "text[]",
                nullable: false,
                defaultValue: new string[0]);

            migrationBuilder.AddColumn<string[]>(
                name: "include_patterns",
                table: "describe_providers",
                type: "text[]",
                nullable: false,
                defaultValue: new string[0]);

            migrationBuilder.AddColumn<string>(
                name: "max_safety",
                table: "describe_providers",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "require_vision_check",
                table: "describe_providers",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "safety_check_settings",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    mode = table.Column<string>(type: "text", nullable: false),
                    vision_kind = table.Column<string>(type: "text", nullable: false),
                    vision_base_url = table.Column<string>(type: "text", nullable: true),
                    vision_model = table.Column<string>(type: "text", nullable: true),
                    created = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    last_modified = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_safety_check_settings", x => x.id);
                });

            migrationBuilder.Sql("""
                DO $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'nunam_api') THEN
                        GRANT SELECT, INSERT, UPDATE, DELETE ON safety_check_settings TO nunam_api;
                    END IF;
                END $$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "safety_check_settings");

            migrationBuilder.DropColumn(
                name: "safety",
                table: "files");

            migrationBuilder.DropColumn(
                name: "safety_score",
                table: "files");

            migrationBuilder.DropColumn(
                name: "safety_source",
                table: "files");

            migrationBuilder.DropColumn(
                name: "exclude_patterns",
                table: "describe_providers");

            migrationBuilder.DropColumn(
                name: "include_patterns",
                table: "describe_providers");

            migrationBuilder.DropColumn(
                name: "max_safety",
                table: "describe_providers");

            migrationBuilder.DropColumn(
                name: "require_vision_check",
                table: "describe_providers");
        }
    }
}
