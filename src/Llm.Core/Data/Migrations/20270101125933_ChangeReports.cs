using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Llm.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class ChangeReports : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Period",
                table: "code_review_tasks",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Period",
                table: "code_review_runs",
                type: "jsonb",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "change_reports",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    RunId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Since = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Content = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "'{}'::jsonb"),
                    Counts = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_change_reports", x => x.Id);
                    table.ForeignKey(
                        name: "FK_change_reports_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_change_reports_code_review_runs_RunId",
                        column: x => x.RunId,
                        principalTable: "code_review_runs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "change_report_people",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ReportId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: true),
                    Repo = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Email = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: false),
                    Content = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "'{}'::jsonb")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_change_report_people", x => x.Id);
                    table.ForeignKey(
                        name: "FK_change_report_people_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_change_report_people_change_reports_ReportId",
                        column: x => x.ReportId,
                        principalTable: "change_reports",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_change_report_people_ReportId",
                table: "change_report_people",
                column: "ReportId");

            migrationBuilder.CreateIndex(
                name: "IX_change_report_people_UserId",
                table: "change_report_people",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_change_reports_CreatedAt",
                table: "change_reports",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_change_reports_RunId",
                table: "change_reports",
                column: "RunId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_change_reports_UserId",
                table: "change_reports",
                column: "UserId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "change_report_people");

            migrationBuilder.DropTable(
                name: "change_reports");

            migrationBuilder.DropColumn(
                name: "Period",
                table: "code_review_tasks");

            migrationBuilder.DropColumn(
                name: "Period",
                table: "code_review_runs");
        }
    }
}
