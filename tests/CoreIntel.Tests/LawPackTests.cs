// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using CoreIntel.Packs;
using CoreIntel.Packs.Sources;

namespace CoreIntel.Tests;

/// <summary>
/// The law pack, from a few of its pages as tools/law-texts.py writes them (tests/fixtures/core-intel/packs/law): 17 U.S.C. § 107,
/// CDPA s.30, the DSM Directive's article 17, Japan's article 51, TRIPS article 13 and the summary of Berne article 9.
/// </summary>
[Collection("process-state")]
public class LawPackTests
{
    static string Root => Path.Combine(AppContext.BaseDirectory, "packfixtures", "law");

    [Fact]
    public void Each_passage_names_its_jurisdiction_provision_and_that_it_is_not_advice()
    {
        var docs = new LawTexts().IterDocs(Root).ToDictionary(d => d.Path);
        var quotation = docs["uk/cdpa-s-30.md"];
        Assert.StartsWith("UK CDPA 1988", quotation.Title);
        Assert.Equal("https://www.legislation.gov.uk/ukpga/1988/48/section/30", quotation.Url);
        Assert.All(docs.Values, d => Assert.All(Chunker.ChunkMarkdown(d.Body), c =>
        {
            Assert.Contains("Legal information, not legal advice", c.HeadingPath);
            Assert.Contains("retrieved 20", c.HeadingPath);
        }));
        Assert.Contains("Jurisdiction: United States.", docs["us/code/17-usc-107.md"].Body);
        Assert.Contains("summary, not the treaty's text", docs["intl/summaries/berne-convention-art-9.md"].Title);
    }

    [Fact]
    public void A_law_pack_answers_by_citation_and_keeps_a_search_to_a_jurisdiction()
    {
        using var dir = new TempDir();
        var outPath = Path.Combine(dir.Path, "law.kpack");
        PackBuilder.BuildPack(new LawTexts(), Root, outPath, "1", FakeEmbedder.Embed, log: TextWriter.Null);
        var packs = PackStore.OpenPacks([outPath]);
        try
        {
            var meta = packs[0].Meta;
            Assert.StartsWith("Legal information, not legal advice", meta["attribution"]);
            Assert.Contains("OGL-UK-3.0", meta["license"]);
            Assert.Equal("0", meta["unresolved_symbol_count"]);
            Assert.Contains("law-uk=uk/", meta["facets"]);

            string Url(string name) => PackStore.LookupSymbol(packs, name).First()["url"]!.GetValue<string>();
            Assert.Contains("section107", Url("17 U.S.C. § 107"));
            Assert.EndsWith("/ukpga/1988/48/section/30", Url("CDPA s.30"));
            Assert.Contains("32019L0790", Url("DSM art.17"));
            Assert.Contains("21994A1223", Url("TRIPS art.13"));

            var uk = PackStore.SearchText(packs, "quotation", "law-uk");
            Assert.NotEmpty(uk);
            Assert.All(uk, r => Assert.StartsWith("uk/", r["doc_path"]!.GetValue<string>()));
            var japan = PackStore.SearchDocs(packs, FakeEmbedder.Vector("term of copyright protection"), "law-jp", limit: 5);
            Assert.NotEmpty(japan);
            Assert.All(japan, r => Assert.StartsWith("jp/", r["doc_path"]!.GetValue<string>()));
            Assert.Single(PackStore.SelectPacks(packs, "law"));
        }
        finally { PackStore.ClosePacks(packs); }
    }
}
