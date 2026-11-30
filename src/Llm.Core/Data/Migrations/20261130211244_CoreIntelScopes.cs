using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Llm.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class CoreIntelScopes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "ScopeId",
                table: "work_projects",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ScopeId",
                table: "conversations",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "core_intel_sources",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Ref = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    Name = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    Detail = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    Present = table.Column<bool>(type: "boolean", nullable: false),
                    SeenAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_core_intel_sources", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "scopes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Key = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Description = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    ParentId = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_scopes", x => x.Id);
                    table.ForeignKey(
                        name: "FK_scopes_scopes_ParentId",
                        column: x => x.ParentId,
                        principalTable: "scopes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "scope_items",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ScopeId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceId = table.Column<Guid>(type: "uuid", nullable: false),
                    Refs = table.Column<List<string>>(type: "text[]", nullable: false, defaultValueSql: "'{}'::text[]"),
                    Paths = table.Column<List<string>>(type: "text[]", nullable: false, defaultValueSql: "'{}'::text[]"),
                    Excluded = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_scope_items", x => x.Id);
                    table.ForeignKey(
                        name: "FK_scope_items_core_intel_sources_SourceId",
                        column: x => x.SourceId,
                        principalTable: "core_intel_sources",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_scope_items_scopes_ScopeId",
                        column: x => x.ScopeId,
                        principalTable: "scopes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "scope_members",
                columns: table => new
                {
                    ScopeId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    PrincipalId = table.Column<Guid>(type: "uuid", nullable: false),
                    Role = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    AddedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_scope_members", x => new { x.ScopeId, x.Kind, x.PrincipalId });
                    table.ForeignKey(
                        name: "FK_scope_members_scopes_ScopeId",
                        column: x => x.ScopeId,
                        principalTable: "scopes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_work_projects_ScopeId",
                table: "work_projects",
                column: "ScopeId");

            migrationBuilder.CreateIndex(
                name: "IX_conversations_ScopeId",
                table: "conversations",
                column: "ScopeId");

            migrationBuilder.CreateIndex(
                name: "IX_core_intel_sources_Kind_Ref",
                table: "core_intel_sources",
                columns: new[] { "Kind", "Ref" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_scope_items_ScopeId_SourceId",
                table: "scope_items",
                columns: new[] { "ScopeId", "SourceId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_scope_items_SourceId",
                table: "scope_items",
                column: "SourceId");

            migrationBuilder.CreateIndex(
                name: "IX_scope_members_PrincipalId",
                table: "scope_members",
                column: "PrincipalId");

            migrationBuilder.CreateIndex(
                name: "IX_scopes_Key",
                table: "scopes",
                column: "Key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_scopes_ParentId",
                table: "scopes",
                column: "ParentId");

            migrationBuilder.AddForeignKey(
                name: "FK_conversations_scopes_ScopeId",
                table: "conversations",
                column: "ScopeId",
                principalTable: "scopes",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_work_projects_scopes_ScopeId",
                table: "work_projects",
                column: "ScopeId",
                principalTable: "scopes",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_conversations_scopes_ScopeId",
                table: "conversations");

            migrationBuilder.DropForeignKey(
                name: "FK_work_projects_scopes_ScopeId",
                table: "work_projects");

            migrationBuilder.DropTable(
                name: "scope_items");

            migrationBuilder.DropTable(
                name: "scope_members");

            migrationBuilder.DropTable(
                name: "core_intel_sources");

            migrationBuilder.DropTable(
                name: "scopes");

            migrationBuilder.DropIndex(
                name: "IX_work_projects_ScopeId",
                table: "work_projects");

            migrationBuilder.DropIndex(
                name: "IX_conversations_ScopeId",
                table: "conversations");

            migrationBuilder.DropColumn(
                name: "ScopeId",
                table: "work_projects");

            migrationBuilder.DropColumn(
                name: "ScopeId",
                table: "conversations");
        }
    }
}
