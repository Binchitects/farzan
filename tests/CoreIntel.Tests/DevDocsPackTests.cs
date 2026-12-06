// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using CoreIntel.Packs;
using CoreIntel.Packs.Sources;

namespace CoreIntel.Tests;

/// <summary>
/// The rust, golang and virtualization packs, from a few pages of each source as tools/dev-docs-packs.py writes them
/// (tests/fixtures/core-intel/packs/{rust,golang,virtualization}, written from tests/fixtures/core-intel/docs-sources).
/// </summary>
[Collection("process-state")]
public class DevDocsPackTests
{
    static string Root(string name) => Path.Combine(AppContext.BaseDirectory, "packfixtures", name);

    static string Url(IReadOnlyList<Pack> packs, string name, string? lang = null) =>
        PackStore.LookupSymbol(packs, name, lang).First()["url"]!.GetValue<string>();

    [Fact]
    public void The_rust_pack_answers_by_path_method_and_error_code_with_each_book_a_facet()
    {
        using var dir = new TempDir();
        var outPath = Path.Combine(dir.Path, "rust.kpack");
        PackBuilder.BuildPack(new RustDocs(), Root("rust"), outPath, "1", FakeEmbedder.Embed, log: TextWriter.Null);
        var packs = PackStore.OpenPacks([outPath]);
        try
        {
            var meta = packs[0].Meta;
            Assert.Equal("rust-docs=abc123", meta["source_commit"]);
            Assert.Equal("MIT OR Apache-2.0", meta["license"]);
            Assert.Equal("0", meta["unresolved_symbol_count"]);
            Assert.StartsWith("rust-book=book/;rust-reference=reference/;rust-by-example=rust-by-example/", meta["facets"]);

            Assert.Equal("https://doc.rust-lang.org/std/vec/struct.Vec.html", Url(packs, "std::vec::Vec"));
            Assert.Equal("https://doc.rust-lang.org/std/vec/struct.Vec.html", Url(packs, "Vec::push"));
            Assert.Equal("https://doc.rust-lang.org/error_codes/E0382.html", Url(packs, "E0382"));
            Assert.Equal("https://doc.rust-lang.org/book/ch04-01-what-is-ownership.html", PackStore.SearchText(packs, "ownership", "rust-book").First()["url"]!.GetValue<string>());

            var vec = PackStore.SearchText(packs, "contiguous growable array", "rust-std");
            Assert.NotEmpty(vec);
            Assert.All(vec, r => Assert.StartsWith("std/", r["doc_path"]!.GetValue<string>()));
            Assert.Empty(PackStore.SearchText(packs, "contiguous growable array", "rust-book"));
            Assert.Single(PackStore.SelectPacks(packs, "rust"));
        }
        finally { PackStore.ClosePacks(packs); }
    }

    [Fact]
    public void The_golang_pack_answers_by_package_name_and_command()
    {
        using var dir = new TempDir();
        var outPath = Path.Combine(dir.Path, "golang.kpack");
        PackBuilder.BuildPack(new GoDocs(), Root("golang"), outPath, "1", FakeEmbedder.Embed, log: TextWriter.Null);
        var packs = PackStore.OpenPacks([outPath]);
        try
        {
            var meta = packs[0].Meta;
            Assert.Equal("fixture=rgv1", meta["source_commit"]);
            Assert.Equal("BSD-3-Clause AND CC-BY-4.0", meta["license"]);
            Assert.Equal("0", meta["unresolved_symbol_count"]);
            Assert.Equal("go-ref=ref/;go-doc=doc/;go-tour=tour/;go-std=std/;go-cmd=cmd-go/", meta["facets"]);

            Assert.Equal("https://pkg.go.dev/net/http", Url(packs, "net/http.Client.Do"));
            Assert.Equal("https://pkg.go.dev/net/http", Url(packs, "http.Get"));
            Assert.Equal("https://go.dev/ref/spec", PackStore.SearchText(packs, "reference manual", "go-ref").First()["url"]!.GetValue<string>());
            Assert.StartsWith("https://pkg.go.dev/cmd/go", Url(packs, "go build"));
            Assert.Equal("https://pkg.go.dev/net/http", Url(packs, "http.StatusOK"));
            Assert.Equal("https://pkg.go.dev/net/http", Url(packs, "net/http.DefaultClient"));
            Assert.Empty(PackStore.SearchText(packs, "goroutine", "go-std"));
            Assert.NotEmpty(PackStore.SearchText(packs, "goroutine", "go-tour"));
        }
        finally { PackStore.ClosePacks(packs); }
    }

    [Fact]
    public void The_virtualization_pack_names_commands_and_instructions_and_keeps_to_a_source()
    {
        using var dir = new TempDir();
        var outPath = Path.Combine(dir.Path, "virtualization.kpack");
        PackBuilder.BuildPack(new VirtualizationDocs(), Root("virtualization"), outPath, "1", FakeEmbedder.Embed, log: TextWriter.Null);
        var packs = PackStore.OpenPacks([outPath]);
        try
        {
            var meta = packs[0].Meta;
            Assert.Equal("Apache-2.0 AND CC-BY-4.0 AND LGPL-2.1-or-later", meta["license"]);
            Assert.Contains("VMware's product documentation", meta["attribution"]);
            Assert.Equal("0", meta["unresolved_symbol_count"]);

            Assert.Equal("https://docs.docker.com/reference/cli/docker/container/run/", Url(packs, "docker run"));
            Assert.Equal("https://docs.docker.com/reference/dockerfile/", Url(packs, "FROM"));
            Assert.Equal("https://docs.podman.io/en/latest/markdown/podman-run.1.html", Url(packs, "podman run"));
            Assert.Equal("https://docs.podman.io/en/latest/markdown/podman-run.1.html", Url(packs, "podman-run"));
            Assert.Equal("https://github.com/vmware/govmomi/blob/main/govc/USAGE.md", Url(packs, "govc vm.create"));

            var k8s = PackStore.SearchText(packs, "smallest deployable units", "kubernetes");
            Assert.NotEmpty(k8s);
            Assert.All(k8s, r => Assert.StartsWith("kubernetes/", r["doc_path"]!.GetValue<string>()));
            Assert.Empty(PackStore.SearchText(packs, "smallest deployable units", "docker"));
            Assert.NotEmpty(PackStore.SearchText(packs, "domain XML", "libvirt"));
            // the pods page says nothing of Docker's bridge network, and the facet "docker-cli" is the CLI reference only
            Assert.All(PackStore.SearchText(packs, "container", "docker-cli"), r => Assert.StartsWith("docker/cli/", r["doc_path"]!.GetValue<string>()));
        }
        finally { PackStore.ClosePacks(packs); }
    }
}
