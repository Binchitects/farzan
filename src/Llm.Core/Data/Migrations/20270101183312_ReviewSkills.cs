using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Llm.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class ReviewSkills : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "SkillMode",
                table: "code_review_tasks",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValueSql: "'auto'");

            migrationBuilder.AddColumn<string>(
                name: "Prompt",
                table: "code_review_runs",
                type: "character varying(8000)",
                maxLength: 8000,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "Skills",
                table: "code_review_runs",
                type: "jsonb",
                nullable: false,
                defaultValueSql: "'{}'::jsonb");

            migrationBuilder.AddColumn<string>(
                name: "Title",
                table: "code_review_runs",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            // A task that named its skills used those and no others: so it goes on.
            migrationBuilder.Sql("""UPDATE code_review_tasks SET "SkillMode" = 'fixed' WHERE cardinality("SkillIds") > 0;""");
            migrationBuilder.Sql("""UPDATE code_review_runs r SET "Title" = t."Name", "Prompt" = t."Prompt" FROM code_review_tasks t WHERE t."Id" = r."TaskId";""");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "SkillMode",
                table: "code_review_tasks");

            migrationBuilder.DropColumn(
                name: "Prompt",
                table: "code_review_runs");

            migrationBuilder.DropColumn(
                name: "Skills",
                table: "code_review_runs");

            migrationBuilder.DropColumn(
                name: "Title",
                table: "code_review_runs");
        }
    }
}
