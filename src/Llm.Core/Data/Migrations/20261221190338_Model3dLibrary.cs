using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Llm.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class Model3dLibrary : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "models_3d",
                columns: table => new
                {
                    Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Engine = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Folder = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    GpuMb = table.Column<int>(type: "integer", nullable: true),
                    Seconds = table.Column<int>(type: "integer", nullable: true),
                    UnitPrice = table.Column<decimal>(type: "numeric", nullable: true),
                    IsDefault = table.Column<bool>(type: "boolean", nullable: false),
                    Note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    TestedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    TestSeconds = table.Column<int>(type: "integer", nullable: true),
                    TestFaces = table.Column<int>(type: "integer", nullable: true),
                    TestError = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_models_3d", x => x.Name);
                });

            migrationBuilder.CreateIndex(
                name: "IX_models_3d_IsDefault",
                table: "models_3d",
                column: "IsDefault",
                unique: true,
                filter: "\"IsDefault\"");

            // The two 3D models the studio always had, under the names jobs, the gallery, the request log and API clients know them by.
            migrationBuilder.Sql("""
                INSERT INTO models_3d ("Name", "Engine", "Folder", "IsDefault", "CreatedAt", "UpdatedAt") VALUES
                  ('TripoSG', 'triposg', 'studio/triposg', true, now(), now()),
                  ('TripoSR', 'triposr', 'studio/triposr', false, now(), now())
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "models_3d");
        }
    }
}
