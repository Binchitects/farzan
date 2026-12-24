// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Text.Json;
using Llm.Api.Knowledge;
using LibGit2Sharp;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.EntityFrameworkCore;
using Llm.Core.Data;
using Llm.Core.Experts;

namespace Llm.Tests;

/// <summary>Who wrote a GitLab wiki page, from the wiki's git history: read from a real repository, and found by the expert finder.</summary>
[Collection(nameof(AppCollection))]
public sealed class WikiAuthorsTests(AppFixture app)
{
    private static string MakeWiki()
    {
        var path = Path.Combine(Path.GetTempPath(), "wikitest-" + Guid.NewGuid().ToString("N"));
        Repository.Init(path);
        using var repo = new Repository(path);
        void Commit(string who, string email, string file, string text, string when)
        {
            var full = Path.Combine(path, file);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, text);
            Commands.Stage(repo, file);
            var sig = new Signature(who, email, DateTimeOffset.Parse(when, System.Globalization.CultureInfo.InvariantCulture));
            repo.Commit("edit " + file, sig, sig);
        }
        Commit("Alice A", "alice@example.test", "deploy.md", "# Deploy", "2026-01-05T09:00:00Z");
        Commit("Dave D", "dave@example.test", "ops/runbook.md", "# Runbook", "2026-02-01T09:00:00Z");
        Commit("Dave D", "dave@example.test", "deploy.md", "# Deploy\nmore", "2026-03-01T09:00:00Z");
        Commit("Bot", "123-bob@users.noreply.gitlab.test", "ops/runbook.md", "# Runbook\nmore", "2026-04-01T09:00:00Z");
        return path;
    }

    private static void Remove(string path)
    {
        foreach (var f in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(f, FileAttributes.Normal);
        }
        Directory.Delete(path, true);
    }

    [Fact]
    public async Task A_wiki_is_cloned_and_its_history_says_who_wrote_each_page_and_who_changed_it_last()
    {
        var wiki = MakeWiki();
        try
        {
            var authors = await new WikiHistory(NullLogger<WikiHistory>.Instance).ReadAsync(wiki, null, CancellationToken.None);
            Assert.NotNull(authors);
            Assert.Equal(("alice@example.test", "dave@example.test"), (authors["deploy.md"].Wrote.Name, authors["deploy.md"].LastChanged!.Name));
            Assert.Equal(ExpertKinds.Author, authors["deploy.md"].Wrote.Kind);
            Assert.Equal(ExpertKinds.Contributor, authors["deploy.md"].LastChanged!.Kind);
            // A private noreply address names no one here: the name is used.
            Assert.Equal(("dave@example.test", "Bot"), (authors["ops/runbook.md"].Wrote.Name, authors["ops/runbook.md"].LastChanged!.Name));
            // A repository that cannot be cloned is null, not an exception.
            Assert.Null(await new WikiHistory(NullLogger<WikiHistory>.Instance).ReadAsync(wiki + "-missing", null, CancellationToken.None));
        }
        finally
        {
            Remove(wiki);
        }
    }

    private sealed class FakeHistory(IReadOnlyDictionary<string, PageAuthors>? answer) : IWikiHistory
    {
        public List<string> Asked { get; } = [];
        public Task<IReadOnlyDictionary<string, PageAuthors>?> ReadAsync(string repositoryUrl, string? token, CancellationToken ct)
        {
            Asked.Add(repositoryUrl);
            return Task.FromResult(answer);
        }
    }

    private WebApplicationFactory<Program> NewApp(IWikiHistory history) => app.Create(app.ConnectionStringFor("wikiauth_" + Guid.NewGuid().ToString("N")[..8]), new FakeGateway(),
        new Dictionary<string, string?> { ["Auth:DataKey"] = "a-data-key-for-wiki-tests", ["GitLab:Url"] = "https://gitlab.test", ["GitLab:BotToken"] = "bot-token", ["Modules:embed"] = "true" },
        s => s.AddSingleton(history));

    [Fact]
    public async Task The_author_of_a_wiki_page_is_found_by_its_subject_only_when_the_source_asks_for_it_and_a_failed_clone_only_says_so()
    {
        app.Mcp.ResetKnowledge();
        var at = DateTimeOffset.Parse("2026-03-01T09:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
        var history = new FakeHistory(new Dictionary<string, PageAuthors> { ["deploy.md"] = new(new DocumentPerson("alice", ExpertKinds.Author, at), new DocumentPerson("dave", ExpertKinds.Contributor, at)) });
        await using var f = NewApp(history);
        var admin = await KnowledgeTests.AdminAsync(f);
        var (_, _) = await KnowledgeTests.PersonAsync(f, admin, "alice");
        var (dave, _) = await KnowledgeTests.PersonAsync(f, admin, "dave");

        // Not asked for: the wiki is not cloned and names no one.
        var (offId, _) = await KnowledgeTests.AddAsync(admin, new { name = "Plain", kind = "gitlab", location = "group/app", issues = false });
        Assert.Empty(history.Asked);
        await admin.Http.DeleteAsync(new Uri($"/api/admin/knowledge/{offId}", UriKind.Relative));

        await KnowledgeTests.AddAsync(admin, new { name = "Engineering", kind = "gitlab", location = "group/app", issues = false, wikiAuthors = true });
        Assert.Equal("https://gitlab.test/group/app.wiki.git", Assert.Single(history.Asked));
        var found = (await dave.JsonAsync(await dave.GetAsync($"/api/experts?q={Uri.EscapeDataString("roll back a deploy release tag")}"))).GetProperty("experts").EnumerateArray()
            .ToDictionary(e => e.GetProperty("login").GetString()!);
        Assert.Equal("author", found["alice"].GetProperty("evidence")[0].GetProperty("kind").GetString());
        Assert.Equal("contributor", found["dave"].GetProperty("evidence")[0].GetProperty("kind").GetString());
    }

    [Fact]
    public async Task A_wiki_that_cannot_be_cloned_is_still_read_and_the_source_says_its_pages_name_no_author()
    {
        app.Mcp.ResetKnowledge();
        await using var f = NewApp(new FakeHistory(null));
        var admin = await KnowledgeTests.AdminAsync(f);
        var (_, source) = await KnowledgeTests.AddAsync(admin, new { name = "Engineering", kind = "gitlab", location = "group/app", issues = false, wikiAuthors = true });
        Assert.Equal("synced", source.GetProperty("state").GetString());
        Assert.True(source.GetProperty("documents").GetInt32() >= 2);
        Assert.Contains("name no author", source.GetRawText(), StringComparison.Ordinal);
        using var scope = f.Services.CreateScope();
        Assert.False(await scope.ServiceProvider.GetRequiredService<AppDbContext>().ExpertSignals.AnyAsync());
    }
}
