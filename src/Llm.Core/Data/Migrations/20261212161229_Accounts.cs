using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Llm.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class Accounts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "account_id",
                schema: "gateway",
                table: "requests",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "first_cost",
                schema: "gateway",
                table: "requests",
                type: "numeric",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "price_cached",
                schema: "gateway",
                table: "requests",
                type: "numeric",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "price_input",
                schema: "gateway",
                table: "requests",
                type: "numeric",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "price_output",
                schema: "gateway",
                table: "requests",
                type: "numeric",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "unit_price",
                schema: "gateway",
                table: "requests",
                type: "numeric",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "billing_accounts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    SubjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    Prepaid = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_billing_accounts", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "account_entries",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    Amount = table.Column<decimal>(type: "numeric", nullable: false),
                    At = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Method = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Reference = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Note = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    ById = table.Column<Guid>(type: "uuid", nullable: true),
                    ByName = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ReversesId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_account_entries", x => x.Id);
                    table.ForeignKey(
                        name: "FK_account_entries_billing_accounts_AccountId",
                        column: x => x.AccountId,
                        principalTable: "billing_accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_requests_account_id",
                schema: "gateway",
                table: "requests",
                column: "account_id",
                filter: "account_id IS NOT NULL")
                .Annotation("Npgsql:IndexInclude", new[] { "cost" });

            migrationBuilder.CreateIndex(
                name: "IX_account_entries_AccountId_At",
                table: "account_entries",
                columns: new[] { "AccountId", "At" });

            migrationBuilder.CreateIndex(
                name: "IX_account_entries_ReversesId",
                table: "account_entries",
                column: "ReversesId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_billing_accounts_Kind_SubjectId",
                table: "billing_accounts",
                columns: new[] { "Kind", "SubjectId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "account_entries");

            migrationBuilder.DropTable(
                name: "billing_accounts");

            migrationBuilder.DropIndex(
                name: "IX_requests_account_id",
                schema: "gateway",
                table: "requests");

            migrationBuilder.DropColumn(
                name: "account_id",
                schema: "gateway",
                table: "requests");

            migrationBuilder.DropColumn(
                name: "first_cost",
                schema: "gateway",
                table: "requests");

            migrationBuilder.DropColumn(
                name: "price_cached",
                schema: "gateway",
                table: "requests");

            migrationBuilder.DropColumn(
                name: "price_input",
                schema: "gateway",
                table: "requests");

            migrationBuilder.DropColumn(
                name: "price_output",
                schema: "gateway",
                table: "requests");

            migrationBuilder.DropColumn(
                name: "unit_price",
                schema: "gateway",
                table: "requests");
        }
    }
}
