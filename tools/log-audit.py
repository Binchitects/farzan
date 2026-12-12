#!/usr/bin/env python3
# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
"""Sends real requests of each kind to an Arena and compares its ledger and request log with what each answer said.

For a test stack: it sends requests (some of them meant to fail), and reads the database.

    ARENA_API_KEY=... tools/log-audit.py --arena http://127.0.0.1:5080 --model NAME \\
        --psql "docker exec CONTAINER psql -U arena -d arena"
"""
import argparse
import datetime
import json
import os
import shlex
import socket
import subprocess
import sys
import time
import urllib.error
import urllib.parse
import urllib.request
import uuid

failures = []


def check(case, what, got, wanted):
    ok = got == wanted
    print(f"  {'ok  ' if ok else 'FAIL'} {case}: {what} = {got!r}" + ("" if ok else f", wanted {wanted!r}"))
    if not ok:
        failures.append(f"{case}: {what}")


class Arena:
    def __init__(self, base, key, psql):
        self.base, self.key, self.psql = base.rstrip("/"), key, shlex.split(psql)

    def post(self, path, body):
        req = urllib.request.Request(self.base + path, data=json.dumps(body).encode(),
                                     headers={"Content-Type": "application/json", "Authorization": f"Bearer {self.key}"})
        try:
            with urllib.request.urlopen(req, timeout=600) as r:
                return r.status, r.read().decode()
        except urllib.error.HTTPError as e:
            return e.code, e.read().decode()

    def abandon(self, path, body, pieces):
        """A streamed request whose caller goes away after a few pieces."""
        url = urllib.parse.urlsplit(self.base)
        data = json.dumps(body).encode()
        with socket.create_connection((url.hostname, url.port or 80), timeout=120) as s:
            s.sendall(f"POST {path} HTTP/1.1\r\nHost: {url.netloc}\r\nAuthorization: Bearer {self.key}\r\n"
                      f"Content-Type: application/json\r\nContent-Length: {len(data)}\r\nConnection: close\r\n\r\n".encode() + data)
            seen = b""
            while seen.count(b'"content"') < pieces:
                chunk = s.recv(4096)
                if not chunk:
                    break
                seen += chunk

    def query(self, sql):
        out = subprocess.run(self.psql + ["-Atc", f"select coalesce(json_agg(q), '[]') from ({sql}) q"],
                             capture_output=True, text=True, check=True).stdout
        return json.loads(out)

    def row(self, since):
        """The one ledger line written since `since`, with its request-log line."""
        for _ in range(60):
            rows = self.query(
                'select g.*, l."State" as log_state, l."Status" as log_status, l."PromptTokens" as log_prompt, '
                'l."CompletionTokens" as log_completion, l."Error" as log_error '
                'from gateway.requests g left join request_log l on l."Id" = g.id '
                f"where g.started_at >= '{since}' and g.surface = 'api'")
            if rows and rows[0]["log_state"] not in (None, "running", "queued"):
                break
            time.sleep(0.5)
        return rows


def events(text):
    for line in text.splitlines():
        if line.startswith("data: ") and line != "data: [DONE]":
            yield json.loads(line[6:])


def price(row):
    """What the row's own prices (per million tokens) make of its tokens."""
    cached = row["cached_tokens"]
    return round(((row["prompt_tokens"] - cached) * row["price_input"] + cached * row["price_cached"]
                  + row["completion_tokens"] * row["price_output"]) / 1_000_000, 10)


def case(arena, name, send, wanted_http, protocol="openai", usage=None):
    print(name)
    since = datetime.datetime.now(datetime.timezone.utc).isoformat()
    said = send()
    rows = arena.row(since)
    check(name, "ledger lines", len(rows), 1)
    if not rows:
        return None
    row = rows[0]
    if wanted_http is not None:
        status, text = said
        check(name, "answer's HTTP status", status, wanted_http)
        check(name, "ledger http_status", row["http_status"], status)
        check(name, "log status", row["log_status"], status)
    check(name, "protocol", row["protocol"], protocol)
    if usage and said[0] == 200:
        prompt, completion, cached = usage(said[1])
        check(name, "prompt tokens", row["prompt_tokens"], prompt)
        check(name, "completion tokens", row["completion_tokens"], completion)
        check(name, "cached tokens", row["cached_tokens"], cached)
        check(name, "log prompt tokens", row["log_prompt"], prompt)
        check(name, "log completion tokens", row["log_completion"], completion)
        if row["price_input"] is not None:
            check(name, "cost from its prices", round(float(row["cost"]), 10), price(row))
    return row


def openai_usage(u):
    return u["prompt_tokens"], u["completion_tokens"], (u.get("prompt_tokens_details") or {}).get("cached_tokens", 0)


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--arena", required=True)
    parser.add_argument("--model", required=True)
    parser.add_argument("--psql", required=True, help="the command that runs psql on Arena's database")
    args = parser.parse_args()
    key = os.environ.get("ARENA_API_KEY")
    if not key:
        parser.error("set ARENA_API_KEY")
    arena = Arena(args.arena, key, args.psql)
    model, mark = args.model, uuid.uuid4().hex[:8]

    def ask(words, **more):
        return {"model": model, "messages": [{"role": "user", "content": words}], "max_tokens": 24, "temperature": 0, **more}

    case(arena, "chat", lambda: arena.post("/v1/chat/completions", ask(f"{mark} Name a colour.")), 200,
         usage=lambda t: openai_usage(json.loads(t)["usage"]))
    case(arena, "streamed", lambda: arena.post("/v1/chat/completions", ask(f"{mark} Name a fruit.", stream=True, stream_options={"include_usage": True})), 200,
         usage=lambda t: openai_usage(next(e["usage"] for e in events(t) if e.get("usage"))))
    long = f"{mark} " + "The river runs past the old mill and under the stone bridge. " * 60 + "What runs past the mill?"
    case(arena, "first of two", lambda: arena.post("/v1/chat/completions", ask(long)), 200, usage=lambda t: openai_usage(json.loads(t)["usage"]))
    again = case(arena, "the same again", lambda: arena.post("/v1/chat/completions", ask(long)), 200, usage=lambda t: openai_usage(json.loads(t)["usage"]))
    if again:
        check("the same again", "some of it cached", again["cached_tokens"] > 0, True)
    stopped = case(arena, "stopped by the caller",
                   lambda: arena.abandon("/v1/chat/completions", ask(f"{mark} Count from one to two hundred.", stream=True, max_tokens=600), 4), None)
    if stopped:
        check("stopped by the caller", "status", stopped["status"], "stopped")
        check("stopped by the caller", "log state", stopped["log_state"], "stopped")
        check("stopped by the caller", "prompt charged", stopped["prompt_tokens"] > 0, True)
        check("stopped by the caller", "completion counted", stopped["completion_tokens"] > 0, True)
    refused = case(arena, "a model that is not there", lambda: arena.post("/v1/chat/completions", ask("Hello", model=f"nothing-{mark}")), 404)
    if refused:
        check("a model that is not there", "log state", refused["log_state"], "refused")
        check("a model that is not there", "no tokens", (refused["prompt_tokens"], refused["completion_tokens"]), (0, 0))
        print(f"       refusal={refused['refusal']!r} error={(refused['error'] or '')[:80]!r}")
    failed = case(arena, "more than the context holds", lambda: arena.post("/v1/chat/completions", ask("word " * 12000)), 400)
    if failed:
        check("more than the context holds", "deployment kept", bool(failed["deployment"]), True)
        check("more than the context holds", "log state", failed["log_state"], "failed")
    case(arena, "Anthropic messages", lambda: arena.post("/v1/messages", ask(f"{mark} Name a river.")), 200, protocol="anthropic",
         usage=lambda t: (lambda u: (u["input_tokens"] + u.get("cache_read_input_tokens", 0), u["output_tokens"], u.get("cache_read_input_tokens", 0)))(json.loads(t)["usage"]))
    case(arena, "Responses", lambda: arena.post("/v1/responses", {"model": model, "input": f"{mark} Name a tree.", "max_output_tokens": 24}), 200, protocol="responses",
         usage=lambda t: (lambda u: (u["input_tokens"], u["output_tokens"], (u.get("input_tokens_details") or {}).get("cached_tokens", 0)))(json.loads(t)["usage"]))

    print(f"\n{len(failures)} mismatch(es)" + ("" if not failures else ": " + "; ".join(failures)))
    sys.exit(1 if failures else 0)


if __name__ == "__main__":
    main()
