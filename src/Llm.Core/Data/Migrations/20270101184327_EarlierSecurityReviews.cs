using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Llm.Core.Data.Migrations
{
    /// <summary>
    /// The security reviews from before there were tasks become runs of no task (trigger "earlier"): each keeps its person, repositories,
    /// commits, report, cost and findings. One of a single repository gets a batch of its own, as every run's security review has.
    /// </summary>
    public partial class EarlierSecurityReviews : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                INSERT INTO security_batches ("Id", "UserId", "Ref", "Cross", "Status", "Model", "PromptTokens", "CompletionTokens", "Error", "CreatedAt", "FinishedAt")
                SELECT "Id", "UserId", "Ref", FALSE, "Status", "Model", 0, 0, "Error", "CreatedAt", "FinishedAt" FROM security_scans WHERE "BatchId" IS NULL;
                UPDATE security_scans SET "BatchId" = "Id" WHERE "BatchId" IS NULL;
                """);
            migrationBuilder.Sql("""
                INSERT INTO code_review_runs ("Id", "UserId", "Title", "Preset", "Status", "Model", "Mode", "Engine", "Repos", "BatchId", "Summary", "PromptTokens", "CompletionTokens", "Error", "Trigger", "CreatedAt", "StartedAt", "FinishedAt")
                SELECT b."Id", b."UserId", b."Title", 'security',
                    CASE WHEN b."Status" IN ('queued', 'running') THEN 'failed' ELSE b."Status" END,
                    COALESCE(b."Model", s.model), CASE WHEN b."Cross" THEN 'together' ELSE 'separate' END, 'quick', COALESCE(s.repos, '[]'::jsonb), b."Id",
                    COALESCE(b."Report", CASE WHEN s.n = 1 THEN s.only ELSE s.each END),
                    b."PromptTokens" + COALESCE(s.prompt, 0), b."CompletionTokens" + COALESCE(s.completion, 0),
                    CASE WHEN b."Status" IN ('queued', 'running') THEN 'The app was upgraded while it ran.' ELSE b."Error" END,
                    'earlier', b."CreatedAt", b."CreatedAt", COALESCE(b."FinishedAt", s.finished, b."CreatedAt")
                FROM security_batches b
                LEFT JOIN LATERAL (
                    SELECT count(*) AS n, max(x."Model") AS model, max(x."FinishedAt") AS finished, sum(x."PromptTokens")::int AS prompt, sum(x."CompletionTokens")::int AS completion, max(x."Summary") AS only,
                        string_agg('## ' || x."Project" || COALESCE('@' || x."Ref", '') || E'\n\n' || x."Summary", E'\n\n' ORDER BY x."CreatedAt", x."Id") AS each,
                        jsonb_agg(jsonb_strip_nulls(jsonb_build_object(
                            'host', CASE WHEN x."Project" ~ '^(github|gitea):' THEN split_part(x."Project", ':', 1) ELSE 'gitlab' END,
                            'project', regexp_replace(x."Project", '^(github|gitea):', ''), 'ref', x."Ref", 'commit', x."Commit")) ORDER BY x."CreatedAt", x."Id") AS repos
                    FROM security_scans x WHERE x."BatchId" = b."Id") s ON TRUE
                WHERE NOT EXISTS (SELECT 1 FROM code_review_runs r WHERE r."BatchId" = b."Id");
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DELETE FROM code_review_runs WHERE "Trigger" = 'earlier';
                UPDATE security_scans SET "BatchId" = NULL WHERE "BatchId" = "Id";
                DELETE FROM security_batches b USING security_scans s WHERE s."Id" = b."Id";
                """);
        }
    }
}
