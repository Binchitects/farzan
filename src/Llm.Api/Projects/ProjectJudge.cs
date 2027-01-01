// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Llm.Api.Chat;
using Llm.Core.Data;
using Llm.Core.Gateway;
using Llm.Core.Identity;
using Llm.Core.Projects;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Llm.Api.Projects;

/// <summary>
/// Use outside the plan: each request that came with no project (a chat in none, a key of no project, nothing named) is read
/// by a model against the person's own projects (their names, descriptions and goals): related to one (it is counted there,
/// marked inferred), or not project related, with a sentence why. An API key's requests are read the same way, never taken
/// as unrelated for coming through a key. A request whose words are not kept (the request log of API requests off, a model
/// left out of it, kept no longer) is not judged; a person in no project has no plan to be outside of. Settings → API keys:
/// Projects:JudgeUse (on), Projects:JudgeModel (empty: the model for small steps). The replica that leads looks every few minutes.
/// </summary>
public sealed partial class ProjectJudge(IServiceScopeFactory scopes, Operations.Replicas replicas, IConfiguration config, TimeProvider clock, ILogger<ProjectJudge> logger)
    : BackgroundService
{
    public const string Related = "related", Unrelated = "unrelated", Unjudged = "unjudged", NoProject = "no-project";

    public static readonly TimeSpan Every = TimeSpan.FromMinutes(5);

    /// <summary>The most requests read in one look, and in one call to the model.</summary>
    public const int MostAtOnce = 300, Batch = 20;

    /// <summary>How far back requests are judged: older ones stay as they were booked.</summary>
    public static readonly TimeSpan Back = TimeSpan.FromDays(30);

    /// <summary>How near in time a request log line must be to a ledger row to be its words (the same person, key and model).</summary>
    public static readonly TimeSpan Near = TimeSpan.FromMinutes(2);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Every, clock);
        do
        {
            if (!replicas.IsLeader || !On)
            {
                continue;
            }
            try
            {
                await JudgeAsync(stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                LogFailed(logger, ex);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private bool On => !bool.TryParse(config["Projects:JudgeUse"], out var on) || on;

    /// <summary>A request to judge: its row, and the words it asked (null: not kept).</summary>
    private sealed record ToJudge(GatewayRequest Row, string? Words);

    /// <summary>One look: up to <see cref="MostAtOnce"/> requests with no project and no reading yet, newest first. Returns how many were settled.</summary>
    public async Task<int> JudgeAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var since = clock.GetUtcNow() - Back;
        var rows = await db.GatewayRequests.Where(r => r.ProjectId == null && r.ProjectFit == null && r.StartedAt >= since)
            .OrderByDescending(r => r.StartedAt).Take(MostAtOnce).ToListAsync(ct);
        if (rows.Count == 0)
        {
            return 0;
        }
        foreach (var r in rows.Where(r => r.UserId is null))
        {
            (r.ProjectFit, r.ProjectFitReason) = (Unjudged, "The master key's: no person to whose projects it could belong.");
        }
        foreach (var r in rows.Where(r => r.UserId is not null && r.Call != "chat"))
        {
            (r.ProjectFit, r.ProjectFitReason) = (Unjudged, $"A {r.Call} request: only questions are read.");
        }
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var access = scope.ServiceProvider.GetRequiredService<Access.AccessService>();
        foreach (var person in rows.Where(r => r.UserId is not null && r.Call == "chat").GroupBy(r => r.UserId!.Value))
        {
            if (await users.FindByIdAsync(person.Key.ToString()) is not { } user)
            {
                continue;
            }
            var projects = await ProjectsOfAsync(db, access, user, ct);
            if (projects.Count == 0)
            {
                foreach (var r in person)
                {
                    (r.ProjectFit, r.ProjectFitReason) = (NoProject, "The person is in no project.");
                }
                continue;
            }
            var asked = await WordsAsync(db, [.. person], ct);
            foreach (var r in asked.Where(a => a.Words is null).Select(a => a.Row))
            {
                (r.ProjectFit, r.ProjectFitReason) = (Unjudged, r.ConversationId is null
                    ? "Its words are not kept (Settings → API keys → Request log of API requests, its models and how long it keeps them)."
                    : "Its chat's words are no longer kept.");
            }
            foreach (var batch in asked.Where(a => a.Words is not null).Chunk(Batch))
            {
                await ReadAsync(scope.ServiceProvider, user, projects, batch, ct);
            }
        }
        await db.SaveChangesAsync(ct);
        return rows.Count(r => r.ProjectFit is not null);
    }

    /// <summary>The active projects the person may add to, with what they are for: their description and goals.</summary>
    public static async Task<List<(Project Project, string About)>> ProjectsOfAsync(AppDbContext db, Access.AccessService access, AppUser user, CancellationToken ct)
    {
        var membership = await access.MembershipAsync(user, ct);
        var found = new List<(Project, string)>();
        foreach (var p in await db.Projects.AsNoTracking().Where(p => p.Status == Project.Active).OrderBy(p => p.Name).ToListAsync(ct))
        {
            if (!ProjectAccess.Holds(await ProjectAccess.RoleAsync(db, p, user.Id, membership, ct), ProjectMember.Contributor))
            {
                continue;
            }
            var goals = await db.ProjectGoals.AsNoTracking().Where(g => g.ProjectId == p.Id && g.Status != ProjectGoal.Dropped).OrderBy(g => g.Position)
                .Select(g => g.Title).Take(12).ToListAsync(ct);
            found.Add((p, $"{p.Description}{(goals.Count > 0 ? " Goals: " + string.Join("; ", goals) : "")}"));
        }
        return found;
    }

    /// <summary>
    /// What each request asked: an API request's from the request log (the line of the same person, key and model nearest in
    /// time, within <see cref="Near"/>), a chat's from its chat (its person's question before the request); null when not kept.
    /// </summary>
    private static async Task<List<ToJudge>> WordsAsync(AppDbContext db, List<GatewayRequest> rows, CancellationToken ct)
    {
        var user = rows[0].UserId!.Value;
        var from = rows.Min(r => r.StartedAt) - Near;
        var to = rows.Max(r => r.StartedAt) + Near;
        var logged = await db.RequestLog.AsNoTracking().Where(p => p.UserId == user && p.At >= from && p.At <= to)
            .Select(p => new { p.Id, p.KeyToken, p.Model, p.At, p.Prompt, p.PromptTokens, p.CompletionTokens }).ToListAsync(ct);
        // Each line is one request's: taken once, the one with the same tokens first.
        var taken = new HashSet<Guid>();
        var chats = rows.Where(r => r.ConversationId is not null).Select(r => r.ConversationId!.Value).Distinct().ToList();
        var questions = await db.ChatMessages.AsNoTracking().Where(m => chats.Contains(m.ConversationId) && m.Role == "user" && m.CreatedAt <= to)
            .OrderByDescending(m => m.CreatedAt).Select(m => new { m.ConversationId, m.CreatedAt, m.Content }).ToListAsync(ct);
        return [.. rows.OrderBy(r => r.StartedAt).Select(r =>
        {
            if (r.ConversationId is { } chat)
            {
                return new ToJudge(r, questions.FirstOrDefault(q => q.ConversationId == chat && q.CreatedAt <= r.StartedAt + Near)?.Content);
            }
            // A line is written when its request arrives, before the ledger's row starts: the earliest one not taken, in order.
            var line = logged.Where(p => !taken.Contains(p.Id) && (r.KeyHash == null || p.KeyToken == r.KeyHash) && p.Model == r.Model
                    && p.At <= r.StartedAt + TimeSpan.FromSeconds(1) && r.StartedAt - p.At <= Near)
                .OrderBy(p => p.PromptTokens == r.PromptTokens && p.CompletionTokens == r.CompletionTokens ? 0 : 1).ThenBy(p => p.At).FirstOrDefault();
            if (line is not null)
            {
                taken.Add(line.Id);
            }
            return new ToJudge(r, line?.Prompt);
        })];
    }

    /// <summary>One call to the model for a batch of a person's requests: each related to one of their projects, or not.</summary>
    private async Task ReadAsync(IServiceProvider services, AppUser user, List<(Project Project, string About)> projects, ToJudge[] batch, CancellationToken ct)
    {
        var model = config["Projects:JudgeModel"]?.Trim() is { Length: > 0 } chosen ? chosen : (await services.GetRequiredService<SmallModel>().ForAsync(user, ct))?.Name;
        if (model is null)
        {
            // No model for small steps here: read at a later look, once there is one.
            return;
        }
        var mask = await services.GetRequiredService<Safeguards.Safeguards>().MaskerAsync(user.Email ?? "", ct);
        var list = new StringBuilder();
        for (var i = 0; i < projects.Count; i++)
        {
            var about = projects[i].About.Length > 600 ? projects[i].About[..600] + "…" : projects[i].About;
            list.Append(CultureInfo.InvariantCulture, $"P{i + 1}: {projects[i].Project.Name}. {about}\n");
        }
        var requests = new StringBuilder();
        for (var i = 0; i < batch.Length; i++)
        {
            var words = mask(batch[i].Words!.Trim());
            requests.Append(CultureInfo.InvariantCulture, $"R{i + 1}: {(words.Length > 1200 ? words[..1200] + "…" : words)}\n");
        }
        var request = new JsonObject
        {
            ["model"] = model,
            ["messages"] = new JsonArray(
                new JsonObject { ["role"] = "system", ["content"] = Prompt },
                new JsonObject { ["role"] = "user", ["content"] = $"<projects>\n{list}</projects>\n<requests>\n{requests}</requests>" }),
            ["stream"] = true, ["max_tokens"] = 60 * batch.Length + 100, ["temperature"] = 0, ["user"] = user.Email!.ToLowerInvariant(),
        };
        var said = new StringBuilder();
        try
        {
            await foreach (var e in services.GetRequiredService<GatewayChat>().StreamAsync(request, user.Email!, new ModelSource(SourceKind.Judge, name: "Project judge"), ct))
            {
                if (e is ContentDelta c)
                {
                    said.Append(c.Text);
                }
            }
        }
        catch (ChatGatewayException ex)
        {
            LogModelFailed(logger, model, ex.Message);
            return;
        }
        var verdicts = Parse(said.ToString(), batch.Length, projects.Count);
        for (var i = 0; i < batch.Length; i++)
        {
            if (verdicts.GetValueOrDefault(i) is not { } v)
            {
                continue;
            }
            var row = batch[i].Row;
            if (v.Project is { } p)
            {
                (row.ProjectId, row.ProjectSource, row.ProjectFit) = (projects[p].Project.Id, "inferred", Related);
            }
            else
            {
                row.ProjectFit = Unrelated;
            }
            row.ProjectFitReason = v.Why.Length > 300 ? v.Why[..299] + "…" : v.Why;
        }
    }

    public const string Prompt = """
        You decide whether each request a person sent to an AI assistant was work for one of their projects. You get their projects
        (P1, P2, …: a name, what it is for, its goals) and their requests (R1, R2, …). A request is related to a project when it is
        work towards it: its subject, its code, its documents, its people or its goals, even when it does not name it. General
        questions a person asks while doing that work (a language feature, a tool's option) are related when they fit the project's
        work. Requests about private matters, other work, or no work at all are unrelated. Do not decide by how the request was
        sent. Answer with one line of JSON per request, nothing else:
        {"r": 1, "project": 2, "why": "..."}  (project: the P number, or null when unrelated; why: one short sentence)
        """;

    public sealed record Verdict(int? Project, string Why);

    /// <summary>The model's lines, by request (0-based): a project number in range, or null; lines it got wrong are left out (read again later).</summary>
    public static Dictionary<int, Verdict> Parse(string said, int requests, int projects)
    {
        var found = new Dictionary<int, Verdict>();
        foreach (var line in said.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var start = line.IndexOf('{', StringComparison.Ordinal);
            var end = line.LastIndexOf('}');
            if (start < 0 || end <= start)
            {
                continue;
            }
            try
            {
                using var doc = JsonDocument.Parse(line[start..(end + 1)]);
                var root = doc.RootElement;
                if (!root.TryGetProperty("r", out var r) || !r.TryGetInt32(out var n) || n < 1 || n > requests)
                {
                    continue;
                }
                int? project = root.TryGetProperty("project", out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var pn) ? pn : null;
                if (project is { } q && (q < 1 || q > projects))
                {
                    continue;
                }
                var why = root.TryGetProperty("why", out var w) && w.ValueKind == JsonValueKind.String ? w.GetString() ?? "" : "";
                found[n - 1] = new Verdict(project - 1, why);
            }
            catch (JsonException)
            {
                // A line it got wrong: that request is read again at the next look.
            }
        }
        return found;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Judging requests against projects failed")]
    private static partial void LogFailed(ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The project judge's model {Model} failed: {Error}")]
    private static partial void LogModelFailed(ILogger logger, string model, string error);
}
