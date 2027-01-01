// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using Branding;
using Llm.Api.Access;
using Llm.Api.Chat;
using Llm.Api.Gateway;
using Llm.Api.Oidc;
using Llm.Api.Operations;
using Llm.Core.Gateway;
using Microsoft.Extensions.Options;

namespace Llm.Api.CoreIntel;

/// <summary>
/// Core Intel's own embedding requests (its index of code, and the searches in it) in the ledger of model requests: Core Intel
/// asks the embedding server itself and tells them here, some at a time. Numbers only: no text, no repository, no person.
/// </summary>
public static class EmbeddingLines
{
    public const int Most = 500;

    /// <param name="Http">The status the embedding server answered with; 0 when it could not be reached.</param>
    public sealed record Line(DateTimeOffset At, int Ms, int Tokens, bool Estimated, int Http);

    public sealed record Body(string? Model, string? Address, IReadOnlyList<Line>? Lines);

    public static void MapEmbeddingLines(this IEndpointRouteBuilder app) =>
        app.MapPost("/api/authz/embeddings", KeepAsync)
            .AllowAnonymous($"{Brand.CoreIntel} tells its embedding requests, for the ledger: {Brand.CoreIntel}'s own credential is checked.");

    private static async Task<IResult> KeepAsync(HttpContext ctx, IDirectLedger ledger, IOptions<CoreIntelOptions> coreIntel, IOptionsMonitor<ChatOptions> chat, TimeProvider clock)
    {
        if (KeyCheck.Caller(ctx, coreIntel.Value, chat.CurrentValue) is { } refused)
        {
            return refused;
        }
        Body? body;
        try
        {
            body = await ctx.Request.ReadFromJsonAsync<Body>(ctx.RequestAborted);
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException)
        {
            body = null;
        }
        if (body?.Lines is not { Count: > 0 and <= Most } lines || ModelSource.Clean(body.Model, 200) is not { Length: > 0 } model)
        {
            return Results.Json(new { error = $"Send {{\"model\": \"...\", \"lines\": [...]}}, at most {Most} lines." }, statusCode: StatusCodes.Status400BadRequest);
        }
        var now = clock.GetUtcNow();
        var caller = new GatewayCaller("", new ModelSource(SourceKind.EmbeddingBuild, (string?)null, "Code index"), "app", "embeddings");
        // One that is long past or ahead (a clock set wrong) is put at now: it was made, and is counted.
        foreach (var l in lines.OfType<Line>())
        {
            var at = l.At > now || l.At < now.AddDays(-2) ? now : l.At;
            ledger.Direct(caller, new DirectUse("embedding", model, body.Address ?? "", at)
            {
                Ended = at.AddMilliseconds(Math.Clamp(l.Ms, 0, 3_600_000)), PromptTokens = Math.Clamp(l.Tokens, 0, 100_000_000), Estimated = l.Estimated,
                Status = l.Http is >= 200 and < 300 ? GatewayRequest.Done : GatewayRequest.Failed, HttpStatus = Math.Clamp(l.Http, 0, 599),
                Failure = l.Http is >= 200 and < 300 ? null : l.Http <= 0 ? "unreachable" : "http",
            });
        }
        return Results.NoContent();
    }
}
