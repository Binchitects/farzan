// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using Llm.Core.Gateway;

namespace Llm.Api.Gateway;

/// <summary>
/// What an API key's request is for, as its caller says it in headers: X-Arena-Source (what it is), X-Arena-Session and
/// X-Arena-Job (what it is part of), X-Arena-Agent (the agent's name). Their word, so it only labels the request in Model use:
/// never what it costs, whose it is or what it may do. The kinds a caller may name are few (<see cref="Allowed"/>): none of
/// the app's own, so a key's request cannot pass for a review or a benchmark of Arena's.
/// </summary>
public static class KeySource
{
    public const string SourceHeader = "X-Arena-Source";
    public const string SessionHeader = "X-Arena-Session";
    public const string AgentHeader = "X-Arena-Agent";
    public const string JobHeader = "X-Arena-Job";
    /// <summary>The company memories the request carries (Llm.Core.Chat.CompanyMemory), by their ids, with commas.</summary>
    public const string MemoryHeader = "X-Arena-Memory";
    private const int MostMemories = 128;

    /// <summary>The most of a session's or a job's id that is kept (128, what Code Arena sends at most): both, and the stroke between them, fit the ledger's column.</summary>
    public const int MostId = (ModelSource.MostRef - 1) / 2;

    /// <summary>What X-Arena-Source may say. Anything else, and no header, is an API key's request.</summary>
    public static readonly IReadOnlyList<SourceKind> Allowed = [SourceKind.CodeArena, SourceKind.Agent, SourceKind.SubAgent, SourceKind.Automation];

    /// <summary>
    /// What a key's request is for: a code review run's own key says it, whatever the request's headers say; any other's is
    /// what its caller says.
    /// </summary>
    public static ModelSource Of(HttpRequest request, KeyHolder? holder) => holder?.RunId is { } run ? ForRun(run, holder.RunName) : Of(request);

    /// <summary>A code review run in the ledger: the same for the calls of its agent and for the app's own about it.</summary>
    public static ModelSource ForRun(Guid run, string? task) => new(SourceKind.Review, run, string.IsNullOrWhiteSpace(task) ? "Code review" : task);

    /// <summary>The source a request names itself; "session/job" when it names both.</summary>
    public static ModelSource Of(HttpRequest request)
    {
        string Said(string header, int most)
        {
            var value = ModelSource.Clean(request.Headers[header].ToString(), 2000);
            // A caller that put a key or a password in the wrong header: it is not kept, nor the part of it that would fit.
            return value.Length > 0 && Safeguards.Secrets.Find(value).Count > 0 ? "" : ModelSource.Clean(value, most);
        }
        var kind = SourceKinds.Find(Said(SourceHeader, 40).ToLowerInvariant()) is { } named && Allowed.Contains(named) ? named : SourceKind.ApiKey;
        var (session, job) = (Said(SessionHeader, MostId), Said(JobHeader, MostId));
        return new ModelSource(kind, session.Length > 0 && job.Length > 0 ? $"{session}/{job}" : session + job, Said(AgentHeader, ModelSource.MostName));
    }

    /// <summary>The ids it names, whole ones only, of those that are ids at all; whether each is an approved item is asked of the store (CompanyMemories.KnownAsync).</summary>
    public static IReadOnlyList<string> Memories(HttpRequest request)
    {
        var said = request.Headers[MemoryHeader].ToString();
        if (said.Length > MostMemories)
        {
            said = said[..(said.LastIndexOf(',', MostMemories) is var end and > 0 ? end : 0)];
        }
        return [.. said.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Where(Company.CompanyMemories.IsId).Distinct(StringComparer.Ordinal)];
    }

    /// <summary>Those of them the company approved: nothing is looked up for a request that names none.</summary>
    public static async Task<IReadOnlyList<string>> KnownMemoriesAsync(HttpContext http, CancellationToken ct) =>
        Memories(http.Request) is { Count: > 0 } ids ? await http.RequestServices.GetRequiredService<Company.CompanyMemories>().KnownAsync(ids, ct) : [];
}
