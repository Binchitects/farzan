#!/usr/bin/env python3
# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
"""
Measures triage on a labelled set: defines the set's workflow on a laya module and evaluates its events.

    tools/triage-eval.py evals/triage/support.json --url http://127.0.0.1:8000

The set is {questions, items: [{state, answers}]} (docs/triage.md). The URL is the module's own, not the app's.
"""
from __future__ import annotations

import argparse
import json
import urllib.request


def main() -> None:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("set", help="the labelled set (JSON)")
    ap.add_argument("--url", default="http://127.0.0.1:8000", help="the laya module")
    ap.add_argument("--workflow", default="eval")
    ap.add_argument("--route-at", type=float, default=0.85)
    args = ap.parse_args()
    with open(args.set, encoding="utf-8") as f:
        labelled = json.load(f)

    def call(method: str, path: str, body: dict) -> dict:
        req = urllib.request.Request(args.url + path, json.dumps(body).encode(), {"Content-Type": "application/json"}, method=method)
        with urllib.request.urlopen(req, timeout=900) as r:
            return json.load(r)

    call("PUT", f"/v1/triage/workflows/{args.workflow}", {"questions": labelled["questions"], "route_at": args.route_at})
    print(json.dumps(call("POST", "/v1/triage/evaluate", {"workflow": args.workflow, "items": labelled["items"]}), indent=2))


if __name__ == "__main__":
    main()
