using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Llm.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class WorkflowScope : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "ScopeId",
                table: "workflows",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_workflows_ScopeId",
                table: "workflows",
                column: "ScopeId");

            migrationBuilder.AddForeignKey(
                name: "FK_workflows_scopes_ScopeId",
                table: "workflows",
                column: "ScopeId",
                principalTable: "scopes",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_workflows_scopes_ScopeId",
                table: "workflows");

            migrationBuilder.DropIndex(
                name: "IX_workflows_ScopeId",
                table: "workflows");

            migrationBuilder.DropColumn(
                name: "ScopeId",
                table: "workflows");
        }
    }
}
