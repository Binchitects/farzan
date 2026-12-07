# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
"""
tools/java-docs.py: the java pack's pages. Only the public API of the exported packages is read, a brace in a string or a
lambda does not end a type, every member says the release it came in and what is gone says by which, javadoc's tags and
Markdown comments become Markdown, and each release's language features leave out a preview since withdrawn. The fixture
(tests/fixtures/core-intel/java-sources) is two small releases written for the test, in the layout --fetch makes.
"""
from __future__ import annotations

import importlib.util
import json
import tempfile
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
SOURCES = ROOT / "tests" / "fixtures" / "core-intel" / "java-sources"
FIXTURE = ROOT / "tests" / "fixtures" / "core-intel" / "packs" / "java"
spec = importlib.util.spec_from_file_location("java_docs", ROOT / "tools" / "java-docs.py")
jd = importlib.util.module_from_spec(spec)
spec.loader.exec_module(jd)


class Java(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        with tempfile.TemporaryDirectory() as d:
            out = Path(d) / "java"
            cls.index = jd.write(SOURCES, out)
            cls.pages = {x["path"]: (out / x["path"]).read_text(encoding="utf-8") for x in cls.index["docs"]}
        cls.docs = {x["path"]: x for x in cls.index["docs"]}

    def names(self, path: str) -> set[str]:
        return {s["name"] for s in self.docs[path]["symbols"]}

    def test_Only_the_public_API_of_exported_packages_is_read(self):
        self.assertFalse([p for p in self.pages if "Unsafe" in p])
        page = self.pages["api/java/lang/Thread.md"]
        self.assertNotIn("packagePrivate", page)
        self.assertNotIn("hidden", page)
        self.assertNotIn("System.out", page)  # no method body
        self.assertIn("api/java/lang/Thread.State.md", self.pages)
        self.assertIn("api/java/lang/Thread.Builder.OfVirtual.md", self.pages)
        self.assertEqual({"java.lang.Thread", "Thread", "Thread.start", "java.lang.Thread.start", "Thread.ofVirtual", "java.lang.Thread.ofVirtual",
                          "Thread.stop", "java.lang.Thread.stop"}, self.names("api/java/lang/Thread.md"))

    def test_A_member_says_the_release_it_came_in_and_what_is_gone_by_which(self):
        page = self.pages["api/java/lang/Thread.md"]
        self.assertTrue(page.startswith("# java.lang.Thread\n"))  # "Virtual threads" under it is not of Java 1.0
        self.assertEqual("java.lang.Thread (since Java 1.0)", self.docs["api/java/lang/Thread.md"]["title"])
        self.assertIn("## Thread.ofVirtual() — since Java 21\n\nJava: since 21 · in 21.", page)
        # no @since of its own in a type older than 8: it may have come at any release up to 8
        self.assertIn("## Thread.start()\n\nJava: since 8 or earlier · in 8, 21. No @since of its own; Thread is since Java 1.0.", page)
        self.assertIn("## Stream.map(Function) — since Java 8\n\nJava: since 8 · in 8, 21.", self.pages["api/java/util/stream/Stream.md"])  # in 8, as its type is
        self.assertIn("- `stop(Throwable)`: gone by Java 21 (last in 8).", page)
        stream = self.pages["api/java/util/stream/Stream.md"]
        self.assertIn("## Stream.toList() — since Java 16", stream)
        self.assertIn("`int[] SIZES`", stream)
        self.assertIn("stop(Throwable)", self.pages["releases/removed-by-java-21.md"])
        self.assertIn("- `Thread.ofVirtual()`: Returns a builder for creating a virtual `Thread`.", self.pages["releases/java-21.md"])
        self.assertEqual("https://docs.oracle.com/en/java/javase/21/docs/api/java.base/java/lang/Thread.html", self.docs["api/java/lang/Thread.md"]["url"])

    def test_Javadoc_tags_and_Markdown_comments_become_Markdown(self):
        page = self.pages["api/java/lang/Thread.md"]
        self.assertIn("## Virtual threads", page)
        self.assertIn("Thread.ofVirtual().start(() -> { });", page)
        self.assertIn("Returns a builder for creating a virtual `Thread`.", page)
        record = self.pages["api/java/lang/Record.md"]
        self.assertIn("equal to this", record)
        self.assertNotIn("{@", record)
        self.assertIn("- `obj`: the reference object with which to compare.", record)
        self.assertIn("documented in Markdown", self.pages["api/java/util/stream/Stream.md"])

    def test_Each_release_says_its_language_features_without_a_preview_since_withdrawn(self):
        index = self.pages["releases/index.md"]
        self.assertIn("lambda expressions and default methods", index)
        self.assertIn("local-variable type inference (`var`)", index)
        self.assertIn("JEP 286: Local-Variable Type Inference", index)
        self.assertIn("source level 16: records.", index)
        self.assertIn("primitive patterns (preview)", index)
        self.assertNotIn("string templates", index)
        self.assertNotIn("underscore", index)

    def test_The_tools_Maven_and_the_licence_are_pages_and_the_provenance_names_the_builds(self):
        self.assertEqual({"javac"}, self.names("tools/javac.md"))
        self.assertIn("`javac` [*options*]", self.pages["tools/javac.md"])
        self.assertTrue(self.pages["maven/pom.md"].startswith("# Maven: Introduction to the POM\n"))
        self.assertIn("CLASSPATH", self.pages["licenses/openjdk.md"])
        self.assertEqual("jdk8u-fixture,jdk-21-fixture", self.index["provenance"])

    def test_The_pack_fixture_is_what_the_tool_writes(self):
        written = json.loads((FIXTURE / "index.json").read_text(encoding="utf-8"))
        self.assertEqual(written, self.index)
        for path, body in self.pages.items():
            self.assertEqual(body, (FIXTURE / path).read_text(encoding="utf-8"), path)


if __name__ == "__main__":
    unittest.main()
