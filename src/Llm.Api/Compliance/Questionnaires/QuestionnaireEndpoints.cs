// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Security.Claims;
using Llm.Api.Access;
using Llm.Api.Endpoints;
using Llm.Api.Identity;
using Llm.Api.Reports;
using Llm.Core.Access;
using Llm.Core.Identity;
using Microsoft.AspNetCore.Identity;

namespace Llm.Api.Compliance.Questionnaires;

public sealed record AnswerRequest(string? Answer);
public sealed record ItemsRequest(List<Guid>? Items);
public sealed record DraftRequest(bool Redo);

/// <summary>
/// /api/admin/compliance/questionnaires: a customer's questionnaire uploaded, answers drafted from the controls and approved policies,
/// edited and approved by a person (compliance.attest), and the file made from what was approved. Reading needs compliance.read.
/// </summary>
public static class QuestionnaireEndpoints
{
    public static void MapQuestionnaires(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/admin/compliance/questionnaires").RequirePermissions(Permissions.ComplianceRead, Permissions.ComplianceAttest);
        g.MapGet("", async (Questionnaires q, QuestionnaireDrafter drafter, CancellationToken ct) => Results.Ok(new { questionnaires = await q.ListAsync(drafter.IsRunning, ct) }));
        g.MapPost("", ImportAsync).DisableAntiforgery();
        g.MapGet("/{id:guid}", async (Guid id, Questionnaires q, QuestionnaireDrafter drafter, CancellationToken ct) =>
            await q.GetAsync(id, drafter.IsRunning(id), ct) is { } found ? Results.Ok(new { questionnaire = found.View, items = found.Items }) : Results.NotFound());
        g.MapDelete("/{id:guid}", async (Guid id, Questionnaires q, ClaimsPrincipal p, UserManager<AppUser> users, Audit audit, CancellationToken ct) =>
        {
            if (!await q.DeleteAsync(id, ct))
            {
                return Results.NotFound();
            }
            await audit.WriteAsync("questionnaire.deleted", (await users.GetUserAsync(p))!.UserName ?? "", detail: id.ToString());
            return Results.NoContent();
        });
        g.MapPost("/{id:guid}/draft", async (Guid id, DraftRequest body, ClaimsPrincipal p, UserManager<AppUser> users, Questionnaires q, QuestionnaireDrafter drafter, CancellationToken ct) =>
        {
            if (await q.GetAsync(id, false, ct) is null)
            {
                return Results.NotFound();
            }
            return drafter.Start(id, (await users.GetUserAsync(p))!.Id, body.Redo, out _) ? Results.Accepted() : AuthEndpoints.Problem(409, "draft", "Its answers are being drafted already.");
        });
        g.MapPut("/{id:guid}/items/{item:guid}", async (Guid id, Guid item, AnswerRequest body, Questionnaires q, CancellationToken ct) =>
        {
            var (made, problem) = await q.EditAsync(id, item, body.Answer ?? "", ct);
            return made is not null ? Results.Ok(made) : problem is not null ? AuthEndpoints.Problem(400, "answer", problem) : Results.NotFound();
        });
        g.MapPost("/{id:guid}/approve", async (Guid id, ItemsRequest body, ClaimsPrincipal p, UserManager<AppUser> users, Questionnaires q, Audit audit, CancellationToken ct) =>
        {
            var me = (await users.GetUserAsync(p))!;
            var n = await q.ApproveAsync(id, body.Items ?? [], me.UserName ?? "", ct);
            if (n > 0)
            {
                await audit.WriteAsync("questionnaire.approved", me.UserName ?? "", detail: $"{id}: {n} answers");
            }
            return Results.Ok(new { approved = n });
        });
        g.MapPost("/{id:guid}/withdraw", async (Guid id, ItemsRequest body, ClaimsPrincipal p, UserManager<AppUser> users, Questionnaires q, Audit audit, CancellationToken ct) =>
        {
            var n = await q.WithdrawAsync(id, body.Items ?? [], ct);
            if (n > 0)
            {
                await audit.WriteAsync("questionnaire.withdrawn", (await users.GetUserAsync(p))!.UserName ?? "", detail: $"{id}: {n} answers");
            }
            return Results.Ok(new { withdrawn = n });
        });
        g.MapGet("/{id:guid}/export", async (Guid id, string? format, ClaimsPrincipal p, UserManager<AppUser> users, Questionnaires q, Audit audit, CancellationToken ct) =>
        {
            if (await q.ExportAsync(id, ct) is not { } made)
            {
                return Results.NotFound();
            }
            var file = ReportFiles.Result(made.Document, format ?? "xlsx", made.Document.Title);
            if (file is null)
            {
                return AuthEndpoints.Problem(400, "format", $"The format is one of: {string.Join(", ", ReportFiles.Formats)}.");
            }
            await audit.WriteAsync("questionnaire.exported", (await users.GetUserAsync(p))!.UserName ?? "", detail: $"{made.Document.Title}: {made.Approved} approved, {made.Left} left for a person");
            return file;
        });
    }

    private static async Task<IResult> ImportAsync(HttpRequest request, ClaimsPrincipal p, UserManager<AppUser> users, Questionnaires q, Audit audit, CancellationToken ct)
    {
        if (!request.HasFormContentType || (await request.ReadFormAsync(ct)).Files.GetFile("file") is not { } file)
        {
            return AuthEndpoints.Problem(400, "file", "Send the questionnaire as the form's \"file\" (.xlsx or .csv).");
        }
        if (file.Length > Questionnaires.MostBytes)
        {
            return AuthEndpoints.Problem(400, "file", $"A questionnaire is at most {Questionnaires.MostBytes / 1024 / 1024} MB.");
        }
        using var memory = new MemoryStream();
        await file.CopyToAsync(memory, ct);
        var form = await request.ReadFormAsync(ct);
        var me = (await users.GetUserAsync(p))!;
        var (made, problem) = await q.ImportAsync(me, file.FileName, memory.ToArray(), form["title"].ToString(), form["questionColumn"].ToString(), ct);
        if (made is null)
        {
            return AuthEndpoints.Problem(400, "file", problem ?? "It could not be read.");
        }
        await audit.WriteAsync("questionnaire.uploaded", me.UserName ?? "", detail: $"{made.Title}: {made.Questions} questions");
        return Results.Ok(made);
    }
}
