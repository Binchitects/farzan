using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Llm.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class SafeguardLevels : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<List<Guid>>(
                name: "Levels",
                table: "safeguard_rules",
                type: "uuid[]",
                nullable: false,
                defaultValueSql: "'{}'::uuid[]");

            migrationBuilder.CreateTable(
                name: "safeguard_levels",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Description = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    Rank = table.Column<int>(type: "integer", nullable: false),
                    Default = table.Column<bool>(type: "boolean", nullable: false),
                    Off = table.Column<bool>(type: "boolean", nullable: false),
                    Groups = table.Column<List<Guid>>(type: "uuid[]", nullable: false),
                    Roles = table.Column<List<Guid>>(type: "uuid[]", nullable: false),
                    People = table.Column<List<Guid>>(type: "uuid[]", nullable: false),
                    CreatedById = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_safeguard_levels", x => x.Id);
                    table.ForeignKey(
                        name: "FK_safeguard_levels_AspNetUsers_CreatedById",
                        column: x => x.CreatedById,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "IX_safeguard_levels_CreatedById",
                table: "safeguard_levels",
                column: "CreatedById");

            migrationBuilder.CreateIndex(
                name: "IX_safeguard_levels_Default",
                table: "safeguard_levels",
                column: "Default",
                unique: true,
                filter: "\"Default\"");

            migrationBuilder.CreateIndex(
                name: "IX_safeguard_levels_Name",
                table: "safeguard_levels",
                column: "Name",
                unique: true);

            // The levels every company starts with: Standard is where everyone is until a group, role or person is put on another;
            // the rules there are, as before, every rule that names no level. Off applies no rule that does not name it.
            migrationBuilder.Sql("""
                INSERT INTO safeguard_levels ("Id", "Name", "Description", "Rank", "Default", "Off", "Groups", "Roles", "People", "CreatedAt", "UpdatedAt") VALUES
                  (gen_random_uuid(), 'Strict', 'The rules that name no level, and those that name this one: for people who handle the most sensitive work.', 3, false, false, '{}', '{}', '{}', now(), now()),
                  (gen_random_uuid(), 'Standard', 'The rules that name no level: what everyone has until a group, role or person is put on another level.', 2, true, false, '{}', '{}', '{}', now(), now()),
                  (gen_random_uuid(), 'Relaxed', 'The rules that name no level, except those that name only Strict and Standard: for people trusted with more.', 1, false, false, '{}', '{}', '{}', now(), now()),
                  (gen_random_uuid(), 'Off', 'No rule, except those that name this level: for people the rules must not touch.', 0, false, true, '{}', '{}', '{}', now(), now());
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "safeguard_levels");

            migrationBuilder.DropColumn(
                name: "Levels",
                table: "safeguard_rules");
        }
    }
}
