// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Text.Json.Nodes;
using Llm.Api.Access;
using Llm.Api.Chat;
using Llm.Api.Chat.Tools;
using Llm.Core.Data;
using Llm.Core.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Llm.Api.Knowledge;

/// <summary>
/// A search of company knowledge as one person: only documents they may read take part. Everyone's,
/// the folders' and websites' the access rules let them read, the GitLab projects they are a member of (by their
/// username; a members list not read for a day no longer counts, as it cannot be checked), the
/// Confluence spaces and restricted pages they may view (by their email or username; read at each
/// sync, and no longer counted a day after the sync was due), what was shared with them or their
/// directory groups in SharePoint, and what a source's admin chose for them where its permissions
/// cannot tell.
/// </summary>
public sealed class KnowledgeSearch(AppDbContext db, AccessService access, Embedder embedder, KnowledgeStore store, Reranker reranker, TimeProvider clock,
    IOptionsMonitor<KnowledgeOptions> options)
{
    private static readonly TimeSpan MembersGrace = TimeSpan.FromDays(1);

    /// <summary>The readers a person is, as documents name them.</summary>
    public async Task<List<string>> ReadersAsync(AppUser user, CancellationToken ct)
    {
        var member = await access.MembershipAsync(user, ct);
        var readers = new List<string> { Readers.Everyone };
        var name = user.UserName?.Trim().ToLowerInvariant() ?? "";
        var email = user.Email?.Trim().ToLowerInvariant() ?? "";
        if (name.Length > 0 || email.Length > 0)
        {
            // GitLab's members are read every 15 minutes, by username; Confluence's people at each sync of their source, by email or username.
            var now = clock.GetUtcNow();
            var members = now - MembersGrace;
            var synced = now - MembersGrace - options.CurrentValue.SyncEvery;
            readers.AddRange(await db.KnowledgeReaders.AsNoTracking()
                .Where(r => r.Key.StartsWith("gitlab:")
                    ? name.Length > 0 && r.People.Contains(name) && r.FetchedAt > members
                    : ((name.Length > 0 && r.People.Contains(name)) || (email.Length > 0 && r.People.Contains(email))) && r.FetchedAt > synced)
                .Select(r => r.Key).Distinct().ToListAsync(ct));
            readers.AddRange(new[] { name, email }.Where(n => n.Contains('@', StringComparison.Ordinal)).Select(Readers.Person));
            // A repository's or project's people by the code host login they proved (Account → Code hosts): their own token said whose it is.
            foreach (var login in await KnowledgeAccess.LinkedLoginsAsync(db, user.Id, ct))
            {
                readers.AddRange(await db.KnowledgeReaders.AsNoTracking().Where(r => !r.Key.StartsWith("gitlab:") && r.People.Contains(login) && r.FetchedAt > synced)
                    .Select(r => r.Key).Distinct().ToListAsync(ct));
            }
        }
        // Their directory groups, as SharePoint names Microsoft Entra groups: by the group's name or ID, as the company sign-in's groups claim
        // does; and the app's groups that stand for one (linked to a directory group, or provisioned by SCIM under the group's name).
        var directory = user.DirectoryGroups.SelectMany(Ldap.LdapDirectory.Names).ToList();
        if (member.Groups.Count > 0)
        {
            directory.AddRange(await db.Groups.AsNoTracking().Where(g => member.Groups.Contains(g.Id) && (g.Directory != null || g.Scim))
                .Select(g => g.Directory ?? g.Name).ToListAsync(ct));
        }
        readers.AddRange(directory.Where(g => g.Trim().Length > 0).Select(Readers.Directory));
        // Folders and websites, and where Confluence's or SharePoint's permissions cannot tell: whom each source's admin chose (its access rules).
        var chosen = await db.KnowledgeSources.AsNoTracking().Where(s => s.Kind != "gitlab").Select(s => s.Id).ToListAsync(ct);
        readers.AddRange(chosen.Where(id => member.MayUse(Core.Access.ResourceKinds.KnowledgeSource, id.ToString())).Select(Readers.Chosen));
        return [.. readers.Distinct()];
    }

    /// <summary>The passages nearest the question that the person may read, best first; at most two of one document.</summary>
    /// <param name="scope">A scope's documents only (<see cref="CoreIntel.ResolvedScope.DocumentKeys"/>); null: no scope.</param>
    public async Task<List<Passage>> SearchAsync(AppUser user, string query, int limit, CancellationToken ct, string[]? scope = null)
    {
        var readers = await ReadersAsync(user, ct);
        var vector = await embedder.QueryAsync(query, ct);
        var found = options.CurrentValue.Hybrid
            ? await store.SearchHybridAsync(vector, query, readers, limit * 4, ct, scope, options.CurrentValue.WordsWeight)
            : await store.SearchAsync(vector, readers, limit * 4, ct, scope);
        return Best(await reranker.RankAsync(query, found, ct), limit);
    }

    /// <summary>The documents linked with the first few of these passages' documents (what they link to, what links to them) that the person may read.</summary>
    public async Task<List<RelatedDocument>> RelatedAsync(AppUser user, IReadOnlyList<Passage> found, CancellationToken ct, string[]? scope = null) =>
        await store.RelatedAsync([.. found.Select(p => p.DocumentId).Distinct().Take(3)], await ReadersAsync(user, ct), 2, ct, scope);

    /// <summary>The best passages, at most two of one document, best first.</summary>
    public static List<Passage> Best(IEnumerable<Passage> found, int limit) =>
        [.. found.GroupBy(p => p.DocumentId).SelectMany(g => g.Take(2)).OrderByDescending(p => p.Score).Take(limit)];
}

/// <summary>
/// Company knowledge, for the chat: search_knowledge finds the passages of the company's documents (GitLab
/// wikis and issues, Confluence, SharePoint, shared folders, websites) that the person may read, each with its title and link to cite.
/// There when an admin has added a source and the embedder runs.
/// </summary>
public sealed class KnowledgeTool(AppDbContext db, Embedder embedder, KnowledgeSearch search, KnowledgeAccess access, CoreIntel.ScopeService scopes) : IChatTool
{
    public const string Function = "search_knowledge", ExplainFunction = "explain_knowledge_access";
    private const int Most = 12;

    public string Id => "knowledge";
    public string Title => "Company knowledge";
    public string Description => "Searches the company's documents you may read (GitLab wikis and issues, Confluence, SharePoint, shared folders, websites), with links to cite.";
    public string Icon => "library";

    public async Task<string?> UnavailableAsync(CancellationToken ct) =>
        !await db.KnowledgeSources.AnyAsync(ct) ? "No knowledge sources yet: an admin adds them under Admin → Knowledge."
        : !await embedder.ReadyAsync(ct) ? "The embedder (the embed module) is not running: company knowledge needs it to search."
        : null;

    public async Task<IToolRun> StartAsync(ToolContext context, CancellationToken ct)
    {
        // A chat locked to a scope searches only its documents.
        var scope = await scopes.ForChatAsync(context.User, context.Conversation, ct);
        return new LocalRun(
        [Schema.Function(Function, "Searches the company's own documents that the person may read: GitLab wikis and issues, Confluence pages, SharePoint files and pages, shared folders and websites. " +
            "Returns the passages that best match, each with its document's title, link and section.",
            new JsonObject
            {
                ["query"] = Schema.Text("What to find, as a question or the words the document would use"),
                ["limit"] = new JsonObject { ["type"] = "integer", ["description"] = $"How many passages (default 6, at most {Most})" },
            }, "query"),
         Schema.Function(ExplainFunction, "Says why the person can or cannot read one company document: who its source lets read it and whether they are among them. " +
            "Use it when they ask why a document does not show up or why they may not open it. It names no other person.",
            new JsonObject { ["document"] = Schema.Text("The document's link as cited, or its key in its source") }, "document")],
        "search_knowledge searches the company's own documents (wikis, issues, Confluence, SharePoint, shared folders, websites) that the person may read. " +
        "Use it for questions about the company's projects, processes, decisions and documents. Answer from the passages, and cite each one you use " +
        "as [its title](its link), or by its title when it has no link. When it finds nothing, say so: do not guess.",
        async (function, args, token) =>
        {
            if (function == ExplainFunction)
            {
                var verdict = await access.ExplainAsync(context.User, Schema.Str(args, "document") ?? "", token);
                return new ToolResult(new JsonObject
                {
                    ["found"] = verdict.Found, ["mayRead"] = verdict.CanRead, ["title"] = verdict.Title, ["source"] = verdict.Source,
                    ["reasons"] = new JsonArray([.. verdict.Reasons.Select(r => (JsonNode)JsonValue.Create(r)!)]),
                    ["note"] = "Tell the person this in plain words. Name no one else who may read the document.",
                }.ToJsonString(Mcp.Plain));
            }
            var query = (Schema.Str(args, "query") ?? "").Trim();
            if (query.Length == 0)
            {
                return new ToolResult("Say what to find in 'query'.", IsError: true);
            }
            var limit = Math.Clamp(args["limit"] is JsonValue v && v.TryGetValue<int>(out var n) ? n : 6, 1, Most);
            List<Passage> found;
            try
            {
                found = await search.SearchAsync(context.User, query, limit, token, scope?.DocumentKeys);
            }
            catch (EmbedderException ex)
            {
                return new ToolResult($"Company knowledge cannot be searched right now: {ex.Message}.", IsError: true);
            }
            var related = found.Count == 0 ? [] : await search.RelatedAsync(context.User, found, token, scope?.DocumentKeys);
            var titles = found.GroupBy(p => p.DocumentId).ToDictionary(g => g.Key, g => g.First().Title);
            return new ToolResult(new JsonObject
            {
                ["query"] = query,
                ["results"] = new JsonArray([.. found.Select(p => (JsonNode)new JsonObject
                {
                    ["title"] = p.Title, ["link"] = p.Url, ["source"] = p.Source, ["section"] = p.Heading, ["passage"] = p.Text, ["score"] = Math.Round(p.Score, 2),
                })]),
                ["related"] = related.Count == 0 ? null : new JsonArray([.. related.Select(r => (JsonNode)new JsonObject
                {
                    ["title"] = r.Title, ["link"] = r.Url, ["source"] = r.Source, ["how"] = $"{r.How} \"{titles.GetValueOrDefault(r.Seed)}\"",
                })]),
                ["note"] = found.Count == 0
                    ? scope is null ? "Nothing the person may read matches. Say so; do not guess."
                        : $"Nothing the person may read in the scope {scope.Name} matches. Say so; do not guess, and do not look outside the scope."
                    : "Cite each passage you use as [title](link), or by its title when it has no link.",
                ["scope"] = scope?.Key,
            }.ToJsonString(Mcp.Plain));
        });
    }
}
