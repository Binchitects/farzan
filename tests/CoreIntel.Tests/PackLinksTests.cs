// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using CoreIntel.Packs;
using CoreIntel.Packs.Sources;
using CoreIntel.Util;
using Microsoft.Data.Sqlite;

namespace CoreIntel.Tests;

/// <summary>The links a pack's pages make to each other: kept as a table, shown with how sure each is.</summary>
[Collection("process-state")]
public class PackLinksTests
{
    sealed class Tiny : ISource
    {
        public string Name => "tiny";
        public string RepoUrl => "https://example.org/tiny";
        public string Branch => "main";
        public string Subtree => "";
        public string License => "CC0-1.0";
        public string LicenseUrl => "https://example.org/licence";
        public string Attribution => "written for the test";
        public IEnumerable<Doc> IterDocs(string root) =>
        [
            new("ac/ac-2.md", "AC-2 Account Management", "https://example.org/ac-2", "md",
                "# AC-2 Account Management\n\nManage accounts. Related controls: AU-2, AC-6(1) and AMB-77. See the [audit page](../au/au-2.md#x).\n"),
            new("au/au-2.md", "AU-2 Event Logging", "https://example.org/au-2", "md",
                "# AU-2 Event Logging\n\nLog account events as AC-2 asks. Say nothing about the word account, or about AU-2 itself.\n"),
            new("ac/ac-6.1.md", "AC-6(1) Authorize Access", "https://example.org/ac-6-1", "md", "# AC-6(1) Authorize Access\n\nLeast privilege.\n"),
            new("x/one.md", "One", "https://example.org/one", "md", "# One\n\nAMB-77 is defined here.\n"),
            new("x/two.md", "Two", "https://example.org/two", "md", "# Two\n\nAMB-77 is defined here too.\n"),
            new("y/a.md", "A", "https://example.org/doi#a", "md", "# A\n\nOne clause.\n"),
            new("y/b.md", "B", "https://example.org/doi#b", "md", "# B\n\nAnother clause.\n"),
            new("y/c.md", "C", "https://example.org/c", "md", "# C\n\nSee [the publication](https://example.org/doi) and [clause b](https://example.org/doi#b).\n"),
        ];
        public IEnumerable<ApiSymbol> IterSymbols(string root) =>
        [
            new("AC-2", "control", "t", "ac/ac-2.md", "", "Account Management"),
            new("AU-2", "control", "t", "au/au-2.md", "", "Event Logging"),
            new("AC-6(1)", "control", "t", "ac/ac-6.1.md", "", "Authorize Access"),
            new("AMB-77", "control", "t", "x/one.md", "", "one"),
            new("AMB-77", "control", "t", "x/two.md", "", "two"),
        ];
    }

    static string Build(TempDir dir)
    {
        var outPath = Path.Combine(dir.Path, "tiny.kpack");
        PackBuilder.BuildPack(new Tiny(), dir.Path, outPath, "1", FakeEmbedder.Embed, sourceCommit: "abc", log: TextWriter.Null);
        return outPath;
    }

    static (string Path, string How)[] Rows(System.Text.Json.Nodes.JsonNode? side) =>
        side!.AsArray().Select(n => (n!["doc_path"]!.GetValue<string>(), n["how_sure"]!.GetValue<string>())).ToArray();

    [Fact]
    public void A_pages_links_are_the_ones_it_makes_and_the_names_it_uses_that_one_other_page_defines()
    {
        using var dir = new TempDir();
        var packs = PackStore.OpenPacks([Build(dir)]);
        try
        {
            // The DOI two pages share links neither; its anchored form names one.
            Assert.Equal([("y/b.md", "strong")], Rows(PackStore.Related(packs, "y/c.md")!["links_to"]));
            Assert.Equal("5", packs[0].Meta["linked_docs"]);   // the two AMB-77 pages are in no link
            Assert.Equal("4", packs[0].Meta["link_count"]);
            var ac2 = PackStore.Related(packs, "AC-2")!;                       // a name resolves to its page
            Assert.Equal("ac/ac-2.md", ac2["doc_path"]!.GetValue<string>());
            var to = Rows(ac2["links_to"]);
            Assert.Equal(("au/au-2.md", "strong"), to[0]);                     // linked: sure, and not also "likely"
            Assert.Contains(("ac/ac-6.1.md", "likely"), to);                   // AC-6(1) used in the text
            Assert.DoesNotContain(to, r => r.Path.StartsWith("x/"));           // AMB-77 has two pages: not a link
            Assert.DoesNotContain(to, r => r.Path == "ac/ac-2.md");
            Assert.Equal([("au/au-2.md", "likely")], Rows(PackStore.Related(packs, "ac/ac-2.md")!["linked_from"]));
            Assert.Equal([("ac/ac-2.md", "strong")], Rows(PackStore.Related(packs, "au/au-2.md")!["linked_from"]));
            Assert.Equal(("ac/ac-2.md", "likely"), Rows(PackStore.Related(packs, "au/au-2.md")!["links_to"]).Single());
            Assert.Null(PackStore.Related(packs, "nothing/here.md"));
            Assert.Null(PackStore.Related(packs, "AC-2", source: "another"));
            var page = PackStore.GetDoc(packs, "ac/ac-2.md")!;
            Assert.Equal(2, page["related"]!["links_to"]!.GetValue<long>());
            Assert.Equal(1, page["related"]!["linked_from"]!.GetValue<long>());
        }
        finally { PackStore.ClosePacks(packs); }
    }

    [Fact]
    public void A_pack_built_before_links_says_so_and_pack_links_adds_them_to_a_copy_without_changing_the_original()
    {
        using var dir = new TempDir();
        var built = Build(dir);
        var old = Path.Combine(dir.Path, "old.kpack");
        File.Copy(built, old);
        using (var conn = PackFormat.OpenPackWritable(old))
        {
            Sql.Exec(conn, "DROP TABLE doc_links");
            Sql.Exec(conn, "DELETE FROM pack_meta WHERE key IN ('links_version', 'link_count', 'linked_docs')");
        }
        var packs = PackStore.OpenPacks([old]);
        try
        {
            var none = PackStore.Related(packs, "ac/ac-2.md")!;
            Assert.Empty(none["links_to"]!.AsArray());
            Assert.Contains("before links were recorded", none["note"]!.GetValue<string>());
            Assert.False(PackStore.GetDoc(packs, "ac/ac-2.md")!.ContainsKey("related"));
        }
        finally { PackStore.ClosePacks(packs); }

        var copy = Path.Combine(dir.Path, "new.kpack");
        File.Copy(old, copy);
        var (links, linked) = LinkBuilder.AddTo(copy);
        Assert.Equal(4, links);
        Assert.Equal(5, linked);
        packs = PackStore.OpenPacks([copy]);
        try { Assert.NotEmpty(PackStore.Related(packs, "AC-2")!["links_to"]!.AsArray()); }
        finally { PackStore.ClosePacks(packs); }
        Assert.Equal(links.ToString(), PackFormat.ReadMeta(PackFormat.OpenPack(copy))["link_count"]);
    }

    [Fact]
    public void Only_a_name_that_is_not_an_ordinary_word_counts_as_a_mention()
    {
        foreach (var name in new[] { "AC-2", "CWE-79", "CreateFileW", "std::vector", "snake_case", "Art.50", "EAL4" })
            Assert.True(LinkBuilder.Distinctive(name), name);
        foreach (var name in new[] { "the", "open", "Open", "read", "map", "A-1" })
            Assert.False(LinkBuilder.Distinctive(name), name);
    }
}
