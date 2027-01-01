using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Llm.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class CompanyMemory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string[]>(
                name: "source_memories",
                schema: "gateway",
                table: "requests",
                type: "text[]",
                nullable: false,
                defaultValueSql: "'{}'");

            migrationBuilder.AddColumn<bool>(
                name: "CompanyMemoryAgents",
                table: "AspNetUsers",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "CompanyMemoryOff",
                table: "AspNetUsers",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "CompanyMemoryShare",
                table: "AspNetUsers",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "company_memories",
                columns: table => new
                {
                    Id = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    AuthorId = table.Column<Guid>(type: "uuid", nullable: true),
                    Text = table.Column<string>(type: "character varying(8000)", maxLength: 8000, nullable: false),
                    Tags = table.Column<string[]>(type: "text[]", nullable: false, defaultValueSql: "'{}'"),
                    Scope = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    GroupId = table.Column<Guid>(type: "uuid", nullable: true),
                    ProjectId = table.Column<Guid>(type: "uuid", nullable: true),
                    Repository = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false),
                    SourceId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    From = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    Agent = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    State = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    ProposedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    DecidedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    DecidedById = table.Column<Guid>(type: "uuid", nullable: true),
                    Reason = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_company_memories", x => x.Id);
                    table.ForeignKey(
                        name: "FK_company_memories_AspNetUsers_AuthorId",
                        column: x => x.AuthorId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_company_memories_AspNetUsers_DecidedById",
                        column: x => x.DecidedById,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_company_memories_groups_GroupId",
                        column: x => x.GroupId,
                        principalTable: "groups",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_company_memories_work_projects_ProjectId",
                        column: x => x.ProjectId,
                        principalTable: "work_projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "company_memory_policy",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false),
                    Mode = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    Scopes = table.Column<string[]>(type: "text[]", nullable: false, defaultValueSql: "'{}'"),
                    Groups = table.Column<Guid[]>(type: "uuid[]", nullable: false, defaultValueSql: "'{}'"),
                    Projects = table.Column<Guid[]>(type: "uuid[]", nullable: false, defaultValueSql: "'{}'"),
                    Repositories = table.Column<string[]>(type: "text[]", nullable: false, defaultValueSql: "'{}'"),
                    Tags = table.Column<string[]>(type: "text[]", nullable: false, defaultValueSql: "'{}'"),
                    AgentsOff = table.Column<string[]>(type: "text[]", nullable: false, defaultValueSql: "'{}'"),
                    MaxChars = table.Column<int>(type: "integer", nullable: false),
                    KeepDays = table.Column<int>(type: "integer", nullable: false),
                    UndecidedDays = table.Column<int>(type: "integer", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_company_memory_policy", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_company_memories_AuthorId_SourceId",
                table: "company_memories",
                columns: new[] { "AuthorId", "SourceId" },
                unique: true,
                filter: "\"SourceId\" <> ''");

            migrationBuilder.CreateIndex(
                name: "IX_company_memories_DecidedById",
                table: "company_memories",
                column: "DecidedById");

            migrationBuilder.CreateIndex(
                name: "IX_company_memories_GroupId",
                table: "company_memories",
                column: "GroupId");

            migrationBuilder.CreateIndex(
                name: "IX_company_memories_ProjectId",
                table: "company_memories",
                column: "ProjectId");

            migrationBuilder.CreateIndex(
                name: "IX_company_memories_Repository",
                table: "company_memories",
                column: "Repository",
                filter: "\"Repository\" <> ''");

            migrationBuilder.CreateIndex(
                name: "IX_company_memories_State_DecidedAt_Id",
                table: "company_memories",
                columns: new[] { "State", "DecidedAt", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_company_memories_State_ProposedAt",
                table: "company_memories",
                columns: new[] { "State", "ProposedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_company_memories_Text",
                table: "company_memories",
                column: "Text")
                .Annotation("Npgsql:IndexMethod", "GIN")
                .Annotation("Npgsql:TsVectorConfig", "english");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "company_memories");

            migrationBuilder.DropTable(
                name: "company_memory_policy");

            migrationBuilder.DropColumn(
                name: "source_memories",
                schema: "gateway",
                table: "requests");

            migrationBuilder.DropColumn(
                name: "CompanyMemoryAgents",
                table: "AspNetUsers");

            migrationBuilder.DropColumn(
                name: "CompanyMemoryOff",
                table: "AspNetUsers");

            migrationBuilder.DropColumn(
                name: "CompanyMemoryShare",
                table: "AspNetUsers");
        }
    }
}
