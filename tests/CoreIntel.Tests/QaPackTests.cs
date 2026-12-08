// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using CoreIntel.Packs;
using CoreIntel.Packs.Sources;

namespace CoreIntel.Tests;

/// <summary>
/// The qa pack from a few made-up pages of its sources as tools/qa-docs.py writes them
/// (tests/fixtures/core-intel/packs/qa, written from tests/fixtures/core-intel/qa-sources).
/// </summary>
[Collection("process-state")]
public class QaPackTests
{
    static string Url(IReadOnlyList<Pack> packs, string name) => PackStore.LookupSymbol(packs, name, null).First()["url"]!.GetValue<string>();

    [Fact]
    public void The_qa_pack_answers_by_name_with_each_area_and_tool_a_facet()
    {
        using var dir = new TempDir();
        var outPath = Path.Combine(dir.Path, "qa.kpack");
        PackBuilder.BuildPack(SourceCatalog.Sources["qa"](), Path.Combine(AppContext.BaseDirectory, "packfixtures", "qa"), outPath, "1", FakeEmbedder.Embed, log: TextWriter.Null);
        var packs = PackStore.OpenPacks([outPath]);
        try
        {
            var meta = packs[0].Meta;
            Assert.EndsWith("fixture=qa1", meta["source_commit"]);
            Assert.Contains("CC-BY-SA-4.0", meta["license"]);
            Assert.Contains("ISO/IEC/IEEE 29119", meta["attribution"]);
            Assert.Equal("0", meta["unresolved_symbol_count"]);
            Assert.StartsWith("qa-unit=unit/;qa-functional=functional/;qa-performance=performance/", meta["facets"]);

            Assert.Equal("https://jestjs.io/docs/api", Url(packs, "test.each"));
            Assert.Equal("https://playwright.dev/docs/api/class-page", Url(packs, "Page.goto"));
            Assert.StartsWith("https://dequeuniversity.com/rules/axe/4.11/", Url(packs, "color-contrast"));
            Assert.Equal("https://www.iso.org/standard/81291.html", Url(packs, "ISO/IEC/IEEE 29119-4"));

            // a facet keeps a search to its area or tool; every facet's name carries the pack's, so none takes another pack's
            var contrast = PackStore.SearchText(packs, "contrast", "qa-accessibility");
            Assert.NotEmpty(contrast);
            Assert.All(contrast, r => Assert.StartsWith("accessibility/", r["doc_path"]!.GetValue<string>()));
            Assert.All(PackStore.SearchText(packs, "fuzz", "qa-libfuzzer"), r => Assert.StartsWith("security/libfuzzer/", r["doc_path"]!.GetValue<string>()));
            Assert.NotEmpty(PackStore.SearchText(packs, "combination", "qa-nist-practice"));
            Assert.Empty(PackStore.SearchText(packs, "contrast", "qa-unit"));
            Assert.All(packs[0].Facets.Keys, f => Assert.StartsWith("qa-", f));
            Assert.Single(PackStore.SelectPacks(packs, "qa"));
        }
        finally { PackStore.ClosePacks(packs); }
    }
}
