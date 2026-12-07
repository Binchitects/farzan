// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using CoreIntel.Packs;
using CoreIntel.Packs.Sources;

namespace CoreIntel.Tests;

/// <summary>
/// The java pack, from the pages tools/java-docs.py writes (tests/fixtures/core-intel/packs/java, written from
/// tests/fixtures/core-intel/java-sources).
/// </summary>
[Collection("process-state")]
public class JavaPackTests
{
    static string Url(IReadOnlyList<Pack> packs, string name) => PackStore.LookupSymbol(packs, name).First()["url"]!.GetValue<string>();

    [Fact]
    public void The_java_pack_answers_by_type_member_command_and_release_and_records_its_licences()
    {
        using var dir = new TempDir();
        var outPath = Path.Combine(dir.Path, "java.kpack");
        PackBuilder.BuildPack(SourceCatalog.Sources["java"](), Path.Combine(AppContext.BaseDirectory, "packfixtures", "java"), outPath, "1", FakeEmbedder.Embed, log: TextWriter.Null);
        var packs = PackStore.OpenPacks([outPath]);
        try
        {
            var meta = packs[0].Meta;
            Assert.Equal("jdk8u-fixture,jdk-21-fixture", meta["source_commit"]);
            Assert.Equal("GPL-2.0-only WITH Classpath-exception-2.0 AND GPL-2.0-only AND Apache-2.0", meta["license"]);
            Assert.Contains("licenses/openjdk.md", meta["attribution"]);
            Assert.Equal("0", meta["unresolved_symbol_count"]);
            Assert.Equal("java-api=api/;java-releases=releases/;java-tools=tools/;maven=maven/", meta["facets"]);

            var thread = "https://docs.oracle.com/en/java/javase/21/docs/api/java.base/java/lang/Thread.html";
            Assert.Equal(thread, Url(packs, "java.lang.Thread"));
            Assert.Equal(thread, Url(packs, "Thread.ofVirtual"));
            Assert.Equal("https://docs.oracle.com/en/java/javase/21/docs/specs/man/javac.html", Url(packs, "javac"));

            var records = PackStore.SearchText(packs, "base class record", "java-api");
            Assert.NotEmpty(records);
            Assert.All(records, r => Assert.StartsWith("api/", r["doc_path"]!.GetValue<string>()));
            Assert.NotEmpty(PackStore.SearchText(packs, "local-variable type inference", "java-releases"));
            Assert.NotEmpty(PackStore.SearchText(packs, "Project Object Model", "maven"));
            Assert.Empty(PackStore.SearchText(packs, "Project Object Model", "java-api"));
            Assert.Single(PackStore.SelectPacks(packs, "java"));
        }
        finally { PackStore.ClosePacks(packs); }
    }
}
