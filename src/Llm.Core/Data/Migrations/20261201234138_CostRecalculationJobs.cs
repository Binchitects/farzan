using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Llm.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class CostRecalculationJobs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "cost_recalculations",
                schema: "gateway",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    by_id = table.Column<Guid>(type: "uuid", nullable: true),
                    from = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    to = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    only_free = table.Column<bool>(type: "boolean", nullable: false),
                    apply = table.Column<bool>(type: "boolean", nullable: false),
                    state = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    cursor = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    request_rows = table.Column<int>(type: "integer", nullable: false),
                    requests_before = table.Column<decimal>(type: "numeric(18,9)", precision: 18, scale: 9, nullable: false),
                    requests_after = table.Column<decimal>(type: "numeric(18,9)", precision: 18, scale: 9, nullable: false),
                    answer_rows = table.Column<int>(type: "integer", nullable: false),
                    answers_before = table.Column<decimal>(type: "numeric(18,9)", precision: 18, scale: 9, nullable: false),
                    answers_after = table.Column<decimal>(type: "numeric(18,9)", precision: 18, scale: 9, nullable: false),
                    unpriced = table.Column<int>(type: "integer", nullable: false),
                    breakdown = table.Column<string>(type: "jsonb", nullable: false),
                    error = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    finished_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_cost_recalculations", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_cost_recalculations_state",
                schema: "gateway",
                table: "cost_recalculations",
                column: "state");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "cost_recalculations",
                schema: "gateway");
        }
    }
}
