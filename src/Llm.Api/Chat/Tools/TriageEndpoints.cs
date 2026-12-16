// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Text.RegularExpressions;
using Llm.Api.Access;
using Llm.Api.Operations;
using Llm.Core.Access;

namespace Llm.Api.Chat.Tools;

/// <summary>
/// Admin → Tools: triage at scale, events tagged by a cascade (a cache of what was decided, a fast classifier the decision model teaches,
/// and Laya for the rest; services/laya/triage.py). Each call is passed on to the laya module as it came, with its answer.
/// </summary>
public static partial class TriageEndpoints
{
    /// <summary>As much as the laya module takes in one call (16 MiB), thousands of events.</summary>
    public const int MostBytes = 16 * 1024 * 1024;

    [GeneratedRegex("^[a-z0-9][a-z0-9_-]{0,63}$")]
    private static partial Regex WorkflowName();

    public static void MapTriage(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/admin/triage").RequirePermission(Permissions.ToolsManage);
        g.MapGet("/stats", (LayaClient laya, Modules modules, CancellationToken ct) => ForwardAsync(laya, modules, HttpMethod.Get, "/v1/triage/stats", null, ct));
        g.MapPut("/workflows/{name}", async (string name, HttpRequest req, LayaClient laya, Modules modules, CancellationToken ct) =>
            !WorkflowName().IsMatch(name)
                ? Results.BadRequest(new { error = "A workflow's name is lowercase letters, digits, - and _ (at most 64)." })
                : await BodyThen(req, laya, modules, HttpMethod.Put, "/v1/triage/workflows/" + name, ct));
        g.MapPost("/run", (HttpRequest req, LayaClient laya, Modules modules, CancellationToken ct) => BodyThen(req, laya, modules, HttpMethod.Post, "/v1/triage", ct));
        g.MapPost("/evaluate", (HttpRequest req, LayaClient laya, Modules modules, CancellationToken ct) => BodyThen(req, laya, modules, HttpMethod.Post, "/v1/triage/evaluate", ct));
        g.MapPost("/feedback", (HttpRequest req, LayaClient laya, Modules modules, CancellationToken ct) => BodyThen(req, laya, modules, HttpMethod.Post, "/v1/triage/feedback", ct));
    }

    private static async Task<IResult> BodyThen(HttpRequest req, LayaClient laya, Modules modules, HttpMethod method, string path, CancellationToken ct)
    {
        if (req.ContentLength is > MostBytes)
        {
            return Results.Json(new { error = $"Send at most {MostBytes / 1024 / 1024} MiB at once." }, statusCode: StatusCodes.Status413PayloadTooLarge);
        }
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await req.Body.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + read > MostBytes)
            {
                return Results.Json(new { error = $"Send at most {MostBytes / 1024 / 1024} MiB at once." }, statusCode: StatusCodes.Status413PayloadTooLarge);
            }
            buffer.Write(chunk, 0, read);
        }
        return await ForwardAsync(laya, modules, method, path, buffer.ToArray(), ct);
    }

    private static async Task<IResult> ForwardAsync(LayaClient laya, Modules modules, HttpMethod method, string path, byte[]? body, CancellationToken ct)
    {
        if (!await modules.HasAsync(LayaTool.Module, ct))
        {
            return Results.Json(new { error = "The Laya decision model does not run here (the laya module is off: COMPOSE_PROFILES=laya turns it on)." }, statusCode: StatusCodes.Status503ServiceUnavailable);
        }
        try
        {
            var (status, answer) = await laya.ForwardAsync(method, path, body, ct);
            return Results.Text(System.Text.Encoding.UTF8.GetString(answer), "application/json", System.Text.Encoding.UTF8, status);
        }
        catch (LayaException ex)
        {
            return Results.Json(new { error = ex.Message }, statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }
}
