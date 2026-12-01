// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using CoreIntel.Indexing;
using CoreIntel.Store;

namespace CoreIntel.Tests;

/// <summary>semantic_search from 8.4: the files a question's words and meaning find, fused, each with the lines and symbol that answered.</summary>
[Collection("process-state")]
public sealed class FileSearchTests
{
    [Fact]
    public void A_question_in_words_finds_the_files_that_answer_it_first_with_what_found_them()
    {
        using var ix = new TestIndex();
        Embed.Override = FakeEmbedder.Embed;
        try
        {
            var repo = ix.Repo(1, "shop/api");
            var upgrade = ix.File(repo, "deploy/upgrade.sh", "#!/bin/sh\n# Carry the old names: rename the data folder on upgrade.\nmv old new\n", "sh");
            var store = ix.File(repo, "src/Store.cs", "class Store {\n  // Keeps the orders.\n  void Save() {}\n}\n", "csharp");
            ix.Symbol(repo, store, "Save", line: 3, doc: "Keeps the orders.");
            Semantic.BuildSymbolEmbeddings(ix.Conn, FakeEmbedder.Embed);
            Util.Sql.Exec(ix.Conn, "INSERT INTO files_fts(files_fts) VALUES ('rebuild')");

            var found = FileSearch.Search([repo], ix.Conn, "how does an upgrade rename the data folder", 5);
            Assert.Equal("deploy/upgrade.sh", found[0].Path);
            Assert.Equal(1.0, found[0].Score);
            Assert.Contains("words", found[0].How, StringComparison.Ordinal);
            Assert.Equal(2, found[0].Line);

            var orders = FileSearch.Search([repo], ix.Conn, "keeps the orders", 5);
            var hit = Assert.Single(orders, f => f.Path == "src/Store.cs");
            Assert.Equal("Save", hit.Symbol!["name"]!.GetValue<string>());
            Assert.Equal(3, hit.Line);
            // Nothing outside the rows asked for.
            Assert.Empty(FileSearch.Search([999], ix.Conn, "keeps the orders", 5));
        }
        finally { Embed.Override = null; }
    }
}
