using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Llm.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class ReviewTasksByHand : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // A task reads the connected GitLab alone: a repository of another host, or named by its address, is taken out of it.
            migrationBuilder.Sql("""
                UPDATE code_review_tasks SET "Repos" = COALESCE(
                    (SELECT jsonb_agg(x.r ORDER BY x.n) FROM jsonb_array_elements("Repos") WITH ORDINALITY AS x(r, n) WHERE x.r ->> 'host' = 'gitlab'), '[]'::jsonb)
                WHERE EXISTS (SELECT 1 FROM jsonb_array_elements("Repos") AS r WHERE r ->> 'host' IS DISTINCT FROM 'gitlab');
                """);
            // Nothing runs on a schedule any more, so no run says it did.
            migrationBuilder.Sql("""UPDATE code_review_runs SET "Trigger" = 'manual' WHERE "Trigger" = 'schedule';""");

            migrationBuilder.DropIndex(
                name: "IX_code_review_tasks_NextRunAt",
                table: "code_review_tasks");

            migrationBuilder.DropColumn(
                name: "Enabled",
                table: "code_review_tasks");

            migrationBuilder.DropColumn(
                name: "NextRunAt",
                table: "code_review_tasks");

            migrationBuilder.DropColumn(
                name: "Schedule",
                table: "code_review_tasks");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "Enabled",
                table: "code_review_tasks",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "NextRunAt",
                table: "code_review_tasks",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Schedule",
                table: "code_review_tasks",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_code_review_tasks_NextRunAt",
                table: "code_review_tasks",
                column: "NextRunAt");
        }
    }
}
