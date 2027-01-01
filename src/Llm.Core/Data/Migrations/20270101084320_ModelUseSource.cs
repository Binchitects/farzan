using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Llm.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class ModelUseSource : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "source_kind",
                schema: "gateway",
                table: "requests",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValueSql: "'unknown'");

            migrationBuilder.AddColumn<string>(
                name: "source_name",
                schema: "gateway",
                table: "requests",
                type: "character varying(200)",
                maxLength: 200,
                nullable: false,
                defaultValueSql: "''");

            migrationBuilder.AddColumn<string>(
                name: "source_ref",
                schema: "gateway",
                table: "requests",
                type: "character varying(160)",
                maxLength: 160,
                nullable: false,
                defaultValueSql: "''");

            migrationBuilder.CreateIndex(
                name: "IX_requests_source_kind_started_at",
                schema: "gateway",
                table: "requests",
                columns: new[] { "source_kind", "started_at" });

            migrationBuilder.CreateIndex(
                name: "IX_requests_source_name_started_at",
                schema: "gateway",
                table: "requests",
                columns: new[] { "source_name", "started_at" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_requests_source_kind_started_at",
                schema: "gateway",
                table: "requests");

            migrationBuilder.DropIndex(
                name: "IX_requests_source_name_started_at",
                schema: "gateway",
                table: "requests");

            migrationBuilder.DropColumn(
                name: "source_kind",
                schema: "gateway",
                table: "requests");

            migrationBuilder.DropColumn(
                name: "source_name",
                schema: "gateway",
                table: "requests");

            migrationBuilder.DropColumn(
                name: "source_ref",
                schema: "gateway",
                table: "requests");
        }
    }
}
