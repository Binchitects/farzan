using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Llm.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class ApiMediaJobs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "KeyAlias",
                table: "media_jobs",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "KeyHash",
                table: "media_jobs",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "LineId",
                table: "media_jobs",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Model",
                table: "media_jobs",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Surface",
                table: "media_jobs",
                type: "character varying(8)",
                maxLength: 8,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "KeyAlias",
                table: "media_jobs");

            migrationBuilder.DropColumn(
                name: "KeyHash",
                table: "media_jobs");

            migrationBuilder.DropColumn(
                name: "LineId",
                table: "media_jobs");

            migrationBuilder.DropColumn(
                name: "Model",
                table: "media_jobs");

            migrationBuilder.DropColumn(
                name: "Surface",
                table: "media_jobs");
        }
    }
}
