using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Llm.Core.Data.Migrations
{
    /// <summary>
    /// 8.7: the prompt log is the request log. Its tables, keys and indexes are renamed with their rows kept, and what
    /// stored the old names (role permissions, settings, notifications' links) is carried to the new ones.
    /// </summary>
    public partial class RequestLogNames : Migration
    {
        private static readonly (string Old, string New)[] Tables =
            [("prompt_log", "request_log"), ("prompt_log_bodies", "request_log_bodies"), ("prompt_log_files", "request_log_files")];

        private static readonly (string Table, string Old, string New)[] Constraints =
        [
            ("request_log", "PK_prompt_log", "PK_request_log"),
            ("request_log", "FK_prompt_log_AspNetUsers_UserId", "FK_request_log_AspNetUsers_UserId"),
            ("request_log_bodies", "PK_prompt_log_bodies", "PK_request_log_bodies"),
            ("request_log_bodies", "FK_prompt_log_bodies_prompt_log_EntryId", "FK_request_log_bodies_request_log_EntryId"),
            ("request_log_files", "PK_prompt_log_files", "PK_request_log_files"),
            ("request_log_files", "FK_prompt_log_files_prompt_log_EntryId", "FK_request_log_files_request_log_EntryId"),
        ];

        private static readonly (string Table, string Old, string New)[] Indexes =
        [
            ("request_log", "IX_prompt_log_At", "IX_request_log_At"),
            ("request_log", "IX_prompt_log_ChatId_At", "IX_request_log_ChatId_At"),
            ("request_log", "IX_prompt_log_UserId_At", "IX_request_log_UserId_At"),
            ("request_log_files", "IX_prompt_log_files_EntryId", "IX_request_log_files_EntryId"),
        ];

        private static readonly (string Old, string New)[] Settings =
        [
            ("Gateway:LogPrompts", "Gateway:LogRequests"),
            ("Gateway:PromptLogFull", "Gateway:RequestLogFull"),
            ("Gateway:PromptLogKeep", "Gateway:RequestLogKeep"),
            ("Gateway:PromptLogPictures", "Gateway:RequestLogPictures"),
            ("Gateway:PromptLogModels", "Gateway:RequestLogModels"),
            ("Retention:PromptLogDays", "Retention:RequestLogDays"),
        ];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            foreach (var (old, @new) in Tables)
            {
                migrationBuilder.RenameTable(name: old, newName: @new);
            }
            foreach (var (table, old, @new) in Constraints)
            {
                migrationBuilder.Sql($"ALTER TABLE \"{table}\" RENAME CONSTRAINT \"{old}\" TO \"{@new}\";");
            }
            foreach (var (table, old, @new) in Indexes)
            {
                migrationBuilder.RenameIndex(name: old, table: table, newName: @new);
            }
            Carry(migrationBuilder, "prompts.review", "requests.review", "/admin/prompts", "/admin/requests", Settings);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (var (table, old, @new) in Indexes)
            {
                migrationBuilder.RenameIndex(name: @new, table: table, newName: old);
            }
            foreach (var (table, old, @new) in Constraints)
            {
                migrationBuilder.Sql($"ALTER TABLE \"{table}\" RENAME CONSTRAINT \"{@new}\" TO \"{old}\";");
            }
            foreach (var (old, @new) in Tables)
            {
                migrationBuilder.RenameTable(name: @new, newName: old);
            }
            Carry(migrationBuilder, "requests.review", "prompts.review", "/admin/requests", "/admin/prompts", [.. Settings.Select(s => (s.New, s.Old))]);
        }

        private static void Carry(MigrationBuilder migrationBuilder, string permission, string renamed, string link, string moved, (string Old, string New)[] settings)
        {
            migrationBuilder.Sql($"UPDATE access_roles SET \"Permissions\" = array_replace(\"Permissions\", '{permission}', '{renamed}') WHERE '{permission}' = ANY(\"Permissions\");");
            foreach (var (old, @new) in settings)
            {
                migrationBuilder.Sql($"UPDATE settings SET key = '{@new}' WHERE key = '{old}';");
            }
            migrationBuilder.Sql($"UPDATE notifications SET \"Link\" = '{moved}' || substr(\"Link\", {link.Length + 1}) WHERE \"Link\" = '{link}' OR \"Link\" LIKE '{link}?%';");
        }
    }
}
