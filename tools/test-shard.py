#!/usr/bin/env python3
# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
"""One shard of the API's tests, for CI: a `dotnet test --filter` that holds every test class whose
position in the sorted list of classes is SHARD (1-based) modulo COUNT. The shards together are every
test: a class lands in exactly one.

    dotnet test tests/Llm.Tests --list-tests --no-build | python3 tools/test-shard.py SHARD COUNT

Prints the filter. Given --verify and the list on stdin, it checks instead that COUNT shards cover every
test class once, and prints how many classes each holds."""
import re
import sys


def classes(listing):
    found = set()
    for line in listing.splitlines():
        if line.startswith("    ") and not line.startswith("     "):
            name = line.strip().split("(")[0]
            if "." in name:
                found.add(name.rsplit(".", 1)[0])
    return sorted(found)


def shard(all_classes, number, count):
    return [c for i, c in enumerate(all_classes) if i % count == number - 1]


def main(argv):
    verify = "--verify" in argv
    args = [a for a in argv[1:] if a != "--verify"]
    if len(args) != 2 or not all(re.fullmatch(r"[1-9][0-9]*", a) for a in args):
        sys.exit(__doc__)
    number, count = int(args[0]), int(args[1])
    if number > count:
        sys.exit("test-shard: SHARD is at most COUNT")
    everything = classes(sys.stdin.read())
    if not everything:
        sys.exit("test-shard: no tests listed on stdin")
    if verify:
        parts = [shard(everything, n, count) for n in range(1, count + 1)]
        assert sorted(sum(parts, [])) == everything, "the shards do not cover every class once"
        print(f"{len(everything)} classes in {count} shards: " + ", ".join(str(len(p)) for p in parts))
        return
    mine = shard(everything, number, count)
    if not mine:
        sys.exit(f"test-shard: shard {number} of {count} holds no class")
    print("|".join(f"FullyQualifiedName~{c}." for c in mine))


main(sys.argv)
