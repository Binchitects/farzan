# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
"""
tools/dev-docs-packs.py: the rust, golang and virtualization packs' pages. mdBook's includes read their listings' anchors,
rustdoc's pages lose their navigation and keep their methods, Go's doc comments become Markdown (a tab's indent code, a
list's continuation lines stay in it), the go command's help is a page per command, Podman's shared options are filled in,
and Docker's CLI reference is written from the YAML its site is generated from. The fixture (tests/fixtures/core-intel/docs-sources)
is a few pages of each source as upstream publishes them.
"""
from __future__ import annotations

import importlib.util
import json
import tempfile
import unittest
from pathlib import Path

HERE = Path(__file__).resolve().parent
SCRIPT = HERE.parents[1] / "tools" / "dev-docs-packs.py"
SOURCES = HERE.parents[1] / "tests" / "fixtures" / "core-intel" / "docs-sources"
spec = importlib.util.spec_from_file_location("dev_docs_packs", SCRIPT)
dp = importlib.util.module_from_spec(spec)
spec.loader.exec_module(dp)


def build(pack: str) -> tuple[dict, dict[str, str], dict[str, dict]]:
    with tempfile.TemporaryDirectory() as d:
        out = Path(d) / pack
        index = dp.write(pack, SOURCES, out)
        pages = {x["path"]: (out / x["path"]).read_text(encoding="utf-8") for x in index["docs"]}
        return index, pages, {x["path"]: x for x in index["docs"]}


def names(doc: dict) -> set[str]:
    return {s["name"] for s in doc["symbols"]}


class Rust(unittest.TestCase):
    def test_An_include_reads_the_anchors_region_and_the_book_chapter_is_titled_by_its_heading(self):
        _, pages, docs = build("rust")
        page = pages["book/ch04-01-what-is-ownership.md"]
        self.assertTrue(page.startswith("# What Is Ownership?\n"))
        self.assertIn("let s1 = String::from(\"hello\");", page)
        self.assertNotIn("ANCHOR", page)
        self.assertNotIn("{{#", page)
        self.assertEqual("https://doc.rust-lang.org/book/ch04-01-what-is-ownership.html", docs["book/ch04-01-what-is-ownership.md"]["url"])
        self.assertEqual("https://doc.rust-lang.org/cargo/reference/manifest.html", docs["cargo/reference/manifest.md"]["url"])

    def test_A_rustdoc_page_keeps_its_signature_methods_and_release_and_loses_its_navigation(self):
        _, pages, docs = build("rust")
        page = pages["std/vec/struct.Vec.md"]
        self.assertIn("Stable since Rust 1.0.0.", page)
        self.assertIn("pub struct Vec<T>", page)
        self.assertIn("pub fn push(&mut self, value: T)", page)
        self.assertIn("A contiguous growable array type", page)
        self.assertNotIn("Copy item path", page)
        self.assertNotIn("Expand description", page)
        self.assertNotIn("§", page)
        self.assertEqual({"std::vec::Vec", "Vec", "Vec::push", "std::vec::Vec::push"}, names(docs["std/vec/struct.Vec.md"]))
        self.assertEqual({"E0382"}, names(docs["errors/E0382.md"]))

    def test_The_provenance_is_the_components_checksum_when_nothing_was_fetched_with_git(self):
        index, _, _ = build("rust")
        self.assertEqual("rust-docs=abc123", index["provenance"])


class Golang(unittest.TestCase):
    def test_A_doc_comment_is_markdown_with_its_code_and_lists_kept(self):
        block = ["// Get issues a GET:", "//", "//\tresp, err := Get(url)", "//\tif err != nil {", "//\t}", "//", "// Then:", "//",
                 "//   - first item that runs", "//     over two lines", "//   - second"]
        text = dp.go_doc_text(block)
        self.assertEqual("Get issues a GET:\n\n```go\nresp, err := Get(url)\nif err != nil {\n}\n```\n\nThen:\n\n"
                         "- first item that runs\n  over two lines\n- second", text)

    def test_A_package_page_names_the_exported_declarations_and_leaves_tests_out(self):
        _, pages, docs = build("golang")
        page = pages["std/net/http.md"]
        self.assertTrue(page.startswith("# Package net/http\n"))
        self.assertIn("Package http provides HTTP client and server implementations.", page)
        self.assertIn("`func (c *Client) Do(req *Request) (*Response, error)`", page)
        self.assertNotIn("TestClient", page)
        self.assertNotIn("Copyright", page)
        got = names(docs["std/net/http.md"])
        self.assertLessEqual({"net/http", "http", "net/http.Client", "http.Client", "net/http.Client.Do", "http.Client.Do", "net/http.Get", "http.Get"}, got)

    def test_The_members_of_a_const_group_are_documented_and_named_the_exported_ones_only(self):
        _, pages, docs = build("golang")
        page = pages["std/net/http.md"]
        got = names(docs["std/net/http.md"])
        self.assertLessEqual({"http.StatusOK", "net/http.StatusContinue", "http.DefaultClient"}, got)
        self.assertNotIn("http.statusPrivate", got)
        self.assertIn("StatusOK is the code of a successful request.", page)
        self.assertIn("RFC 9110, 15.2.1", page)  # a member's trailing comment
        self.assertIn("HTTP status codes as registered with IANA.", page)  # the group's comment, for a member with none of its own

    def test_The_go_commands_help_is_a_page_per_command_named_by_its_usage_line(self):
        _, pages, docs = build("golang")
        self.assertTrue(pages["cmd-go/go-build.md"].startswith("# go build: Compile packages and dependencies\n"))
        self.assertEqual({"go build", "go-build"}, names(docs["cmd-go/go-build.md"]))
        self.assertEqual({"go mod", "go-mod"}, names(docs["cmd-go/go-mod.md"]))

    def test_The_websites_json_header_and_template_actions_are_gone_and_the_title_is_the_headers(self):
        _, pages, docs = build("golang")
        self.assertEqual("Effective Go", docs["doc/effective_go.md"]["title"])
        self.assertNotIn("Template", pages["doc/effective_go.md"])
        self.assertNotIn("{{", pages["ref/mod.md"])
        self.assertEqual("https://go.dev/ref/spec", docs["ref/spec.md"]["url"])
        self.assertNotIn("The Go Authors", pages["tour/concurrency.md"])
        self.assertNotIn(".play", pages["tour/concurrency.md"])


@unittest.skipUnless(importlib.util.find_spec("yaml"), "Docker's CLI data needs PyYAML")
class Virtualization(unittest.TestCase):
    def test_Podmans_shared_option_is_filled_in_and_its_pages_are_named_both_ways(self):
        _, pages, docs = build("virtualization")
        page = pages["podman/podman-run.1.md"]
        self.assertTrue(page.startswith("# podman-run - Run a command in a new container\n"))
        self.assertIn("**--name**=*name*", page)
        self.assertNotIn("####>", page)
        self.assertNotIn("@@option", page)
        self.assertIn("generates a random name", page)
        self.assertIn("`{{.Names}}`", page)  # a Go template in the page's own text stays; only shortcodes go
        self.assertEqual({"podman-run", "podman run"}, names(docs["podman/podman-run.1.md"]))

    def test_Dockers_cli_reference_is_written_from_its_data_with_its_aliases_as_symbols(self):
        _, pages, docs = build("virtualization")
        page = pages["docker/cli/docker-container-run.md"]
        self.assertIn("- `--detach`, `-d` bool: Run container in background and print container ID", page)
        self.assertIn("## Examples", page)
        self.assertEqual({"docker container run", "docker run"}, names(docs["docker/cli/docker-container-run.md"]))
        self.assertEqual("https://docs.docker.com/reference/cli/docker/container/run/", docs["docker/cli/docker-container-run.md"]["url"])

    def test_Hugo_shortcodes_go_but_their_text_stays_and_the_dockerfiles_instructions_are_symbols(self):
        _, pages, docs = build("virtualization")
        net = pages["docker/engine/network/_index.md"]
        self.assertNotIn("{{", net)
        self.assertIn("User-defined bridges give automatic DNS resolution", net)
        self.assertTrue(net.startswith("# Networking overview\n\nLearn how networking works"))
        self.assertIn("FROM", names(docs["docker/reference/dockerfile.md"]))
        pods = pages["kubernetes/concepts/workloads/pods/_index.md"]
        self.assertIn("one or more containers, with shared storage", pods)
        self.assertNotIn("<!--", pods)

    def test_Libvirts_rst_titles_are_headings(self):
        _, pages, _ = build("virtualization")
        self.assertTrue(pages["libvirt/formatdomain.md"].startswith("# Domain XML format\n"))
        self.assertIn("## Hypervisors", pages["libvirt/formatdomain.md"])

    def test_Every_page_has_a_link_and_a_unique_path_in_every_pack(self):
        for pack in dp.PACKS:
            index, _, _ = build(pack)
            paths = [d["path"] for d in index["docs"]]
            self.assertEqual(len(paths), len(set(paths)), pack)
            self.assertTrue(all(d["url"].startswith("https://") and d["title"] for d in index["docs"]), pack)
            json.dumps(index)


if __name__ == "__main__":
    unittest.main()
