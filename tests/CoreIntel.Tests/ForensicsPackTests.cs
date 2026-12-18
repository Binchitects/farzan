// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using CoreIntel.Packs;
using CoreIntel.Packs.Sources;

namespace CoreIntel.Tests;

/// <summary>
/// The forensics pack from a few made-up pages of its sources as tools/forensics-docs.py writes them
/// (tests/fixtures/core-intel/packs/forensics, written from tests/fixtures/core-intel/forensics-sources).
/// </summary>
[Collection("process-state")]
public class ForensicsPackTests
{
    static string Url(IReadOnlyList<Pack> packs, string name) => PackStore.LookupSymbol(packs, name, null).First()["url"]!.GetValue<string>();

    [Fact]
    public void The_forensics_pack_answers_by_name_with_each_area_and_source_a_facet()
    {
        using var dir = new TempDir();
        var outPath = Path.Combine(dir.Path, "forensics.kpack");
        PackBuilder.BuildPack(SourceCatalog.Sources["forensics"](), Path.Combine(AppContext.BaseDirectory, "packfixtures", "forensics"), outPath, "1", FakeEmbedder.Embed, log: TextWriter.Null);
        var packs = PackStore.OpenPacks([outPath]);
        try
        {
            var meta = packs[0].Meta;
            Assert.EndsWith("fixture=forensics1", meta["source_commit"]);
            Assert.Contains("GFDL-1.3-or-later", meta["license"]);
            Assert.Contains("ForensicArtifacts", meta["attribution"]);
            Assert.Equal("0", meta["unresolved_symbol_count"]);
            Assert.StartsWith("forensics-methods=methods/;forensics-device=device/;forensics-os=os/", meta["facets"]);

            Assert.Equal("https://www.rfc-editor.org/rfc/rfc3164", Url(packs, "RFC 3164"));
            Assert.StartsWith("https://github.com/SigmaHQ/sigma/blob/master/rules/windows/process_creation/", Url(packs, "Suspicious Certutil Download"));
            Assert.Contains("OTRF/OSSEM-DD", Url(packs, "4688"));

            // a facet keeps a search to its area or source; every facet's name carries the pack's, so none takes another pack's
            var syslog = PackStore.SearchText(packs, "timestamp year time zone", "forensics-rfc");
            Assert.NotEmpty(syslog);
            Assert.All(syslog, r => Assert.StartsWith("methods/rfc/", r["doc_path"]!.GetValue<string>()));
            Assert.NotEmpty(PackStore.SearchText(packs, "certutil urlcache", "forensics-detection"));
            Assert.Empty(PackStore.SearchText(packs, "certutil urlcache", "forensics-methods"));
            Assert.All(packs[0].Facets.Keys, f => Assert.StartsWith("forensics-", f));
            Assert.Single(PackStore.SelectPacks(packs, "forensics"));
        }
        finally { PackStore.ClosePacks(packs); }
    }
}
