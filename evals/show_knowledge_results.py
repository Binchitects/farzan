#!/usr/bin/env python3
# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
"""Prints evals/knowledge-retrieval-results.json as a table: python3 evals/show_knowledge_results.py [file] [split ...]"""
import json, sys
r = json.load(open(sys.argv[1] if len(sys.argv) > 1 else "evals/knowledge-retrieval-results.json"))
for split in sys.argv[2:] or ["dev", "dev/sentence", "dev/heading", "test"]:
    print(split)
    for w, v in r["ways"].items():
        x = v[split]
        print(f"  {w:16} n={x['n']:4} section@3 {x['section_recall_at_3']:.3f} @6 {x['section_recall_at_6']:.3f} @12 {x['section_recall_at_12']:.3f} "
              f"mrr {x['section_mrr']:.3f} | doc@6 {x['document_recall_at_6']:.3f} | {x['median_ms']} ms")
