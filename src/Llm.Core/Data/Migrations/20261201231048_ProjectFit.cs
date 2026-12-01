using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Llm.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class ProjectFit : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "project_fit",
                schema: "gateway",
                table: "requests",
                type: "character varying(12)",
                maxLength: 12,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "project_fit_reason",
                schema: "gateway",
                table: "requests",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "project_source",
                schema: "gateway",
                table: "requests",
                type: "character varying(12)",
                maxLength: 12,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_requests_to_judge",
                schema: "gateway",
                table: "requests",
                columns: new[] { "started_at", "user_id" },
                filter: "project_id IS NULL AND project_fit IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_requests_to_judge",
                schema: "gateway",
                table: "requests");

            migrationBuilder.DropColumn(
                name: "project_fit",
                schema: "gateway",
                table: "requests");

            migrationBuilder.DropColumn(
                name: "project_fit_reason",
                schema: "gateway",
                table: "requests");

            migrationBuilder.DropColumn(
                name: "project_source",
                schema: "gateway",
                table: "requests");
        }
    }
}
