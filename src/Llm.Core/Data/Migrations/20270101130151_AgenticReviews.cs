using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Llm.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class AgenticReviews : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Engine",
                table: "code_review_tasks",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValueSql: "'quick'");

            migrationBuilder.AddColumn<string>(
                name: "Limits",
                table: "code_review_tasks",
                type: "jsonb",
                nullable: false,
                defaultValueSql: "'{}'::jsonb");

            migrationBuilder.AddColumn<string>(
                name: "Checklist",
                table: "code_review_runs",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Engine",
                table: "code_review_runs",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValueSql: "'quick'");

            migrationBuilder.AddColumn<string>(
                name: "ExitReason",
                table: "code_review_runs",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Limits",
                table: "code_review_runs",
                type: "jsonb",
                nullable: false,
                defaultValueSql: "'{}'::jsonb");

            migrationBuilder.AddColumn<string>(
                name: "model",
                schema: "gateway",
                table: "api_keys",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "run_id",
                schema: "gateway",
                table: "api_keys",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "token_budget",
                schema: "gateway",
                table: "api_keys",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "code_review_transcripts",
                columns: table => new
                {
                    RunId = table.Column<Guid>(type: "uuid", nullable: false),
                    Messages = table.Column<string>(type: "text", nullable: false),
                    Cut = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_code_review_transcripts", x => x.RunId);
                    table.ForeignKey(
                        name: "FK_code_review_transcripts_code_review_runs_RunId",
                        column: x => x.RunId,
                        principalTable: "code_review_runs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_api_keys_run_id",
                schema: "gateway",
                table: "api_keys",
                column: "run_id");

            migrationBuilder.AddForeignKey(
                name: "FK_api_keys_code_review_runs_run_id",
                schema: "gateway",
                table: "api_keys",
                column: "run_id",
                principalTable: "code_review_runs",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_api_keys_code_review_runs_run_id",
                schema: "gateway",
                table: "api_keys");

            migrationBuilder.DropTable(
                name: "code_review_transcripts");

            migrationBuilder.DropIndex(
                name: "IX_api_keys_run_id",
                schema: "gateway",
                table: "api_keys");

            migrationBuilder.DropColumn(
                name: "Engine",
                table: "code_review_tasks");

            migrationBuilder.DropColumn(
                name: "Limits",
                table: "code_review_tasks");

            migrationBuilder.DropColumn(
                name: "Checklist",
                table: "code_review_runs");

            migrationBuilder.DropColumn(
                name: "Engine",
                table: "code_review_runs");

            migrationBuilder.DropColumn(
                name: "ExitReason",
                table: "code_review_runs");

            migrationBuilder.DropColumn(
                name: "Limits",
                table: "code_review_runs");

            migrationBuilder.DropColumn(
                name: "model",
                schema: "gateway",
                table: "api_keys");

            migrationBuilder.DropColumn(
                name: "run_id",
                schema: "gateway",
                table: "api_keys");

            migrationBuilder.DropColumn(
                name: "token_budget",
                schema: "gateway",
                table: "api_keys");
        }
    }
}
