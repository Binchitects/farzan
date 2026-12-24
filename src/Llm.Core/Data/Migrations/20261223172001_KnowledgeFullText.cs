using Microsoft.EntityFrameworkCore.Migrations;
using NpgsqlTypes;

#nullable disable

namespace Llm.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class KnowledgeFullText : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<NpgsqlTsVector>(
                name: "TitleSearch",
                table: "knowledge_documents",
                type: "tsvector",
                nullable: true,
                computedColumnSql: "to_tsvector('simple', \"Title\")",
                stored: true);

            migrationBuilder.AddColumn<NpgsqlTsVector>(
                name: "Search",
                table: "knowledge_chunks",
                type: "tsvector",
                nullable: true,
                computedColumnSql: "to_tsvector('simple', coalesce(\"Heading\", '') || ' ' || \"Text\")",
                stored: true);

            migrationBuilder.CreateIndex(
                name: "IX_knowledge_documents_TitleSearch",
                table: "knowledge_documents",
                column: "TitleSearch")
                .Annotation("Npgsql:IndexMethod", "gin");

            migrationBuilder.CreateIndex(
                name: "IX_knowledge_chunks_Search",
                table: "knowledge_chunks",
                column: "Search")
                .Annotation("Npgsql:IndexMethod", "gin");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_knowledge_documents_TitleSearch",
                table: "knowledge_documents");

            migrationBuilder.DropIndex(
                name: "IX_knowledge_chunks_Search",
                table: "knowledge_chunks");

            migrationBuilder.DropColumn(
                name: "TitleSearch",
                table: "knowledge_documents");

            migrationBuilder.DropColumn(
                name: "Search",
                table: "knowledge_chunks");
        }
    }
}
