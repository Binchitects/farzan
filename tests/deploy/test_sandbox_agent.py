# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
"""
The code review agent's kind of deploy/services/sandbox/runner.py (SANDBOX_RUN=code-arena), run in this process with a
stand-in for Code Arena (tests/fakes/code-arena) and a stand-in for the app, which answers the agent's requests from
the jobs folder as the app does. As in test_sandbox_runner.py, the switch to the job's own user is left out.
"""
from __future__ import annotations

import io
import json
import os
import resource
import subprocess
import tarfile
import threading
import time
import urllib.error
import urllib.request
from pathlib import Path
from unittest import mock

from test_sandbox_runner import RunnerBase

FAKE = Path(__file__).resolve().parents[1] / "fakes" / "code-arena"
JOB = "00000000000000000000000000000001"
KEY = "sk-the-runs-own"


class AgentTests(RunnerBase):
    def setUp(self):
        super().setUp()
        r = self.runner
        # A limit of a user's processes counts all of ours here, this machine's own work among them.
        r.AGENT_PROCESSES = resource.getrlimit(resource.RLIMIT_NPROC)[1]
        r.RUN_KIND, r.CODE_ARENA, r.MAX_TIMEOUT, r.STOP_GRACE = "code-arena", str(FAKE), 60, 3
        with mock.patch.object(r.os, "chown"):
            r.prepare()
        self.asked: list[dict] = []
        self.answer = lambda args: {"status": 200, "headers": {"Content-Type": "application/json"}, "body": "{}"}

    def app(self, stop: threading.Event):
        """The app's side of the calls: each answered as it comes."""
        calls = self.dir / "jobs" / "calls" / JOB
        n = 1
        while not stop.is_set():
            path = calls / f"{n}.json"
            if not path.exists():
                time.sleep(0.01)
                continue
            call = json.loads(path.read_text())
            self.asked.append(call)
            tmp = calls / f".tmp-{n}.out.json"
            tmp.write_text(json.dumps(self.answer(call["args"])))
            tmp.rename(calls / f"{n}.out.json")
            n += 1

    def run_agent(self, scenario: str, files: dict[str, str] | None = None, timeout: int = 30, during=None, members=None, skills: dict[str, str] | None = None, **agent) -> dict:
        src = self.dir / "jobs" / "run" / JOB
        (src / "files").mkdir(parents=True)
        (src / "job.json").write_text(json.dumps({"code": "", "timeout": timeout, "calls": True, "files": ["workspace.tar", "job.json"],
                                                  "agent": {"key": KEY, "cpus": 1, "memory_mb": 512, "disk_mb": 50, **agent}}))
        (src / "files" / "job.json").write_text(json.dumps({"prompt": "Review it.", "model": "a-model"}))
        with tarfile.open(src / "files" / "workspace.tar", "w") as tar:
            for name, text in {"scenario": scenario + "\n", "src/app.py": "print(1)\n", **(files or {})}.items():
                info = tarfile.TarInfo(name)
                info.size = len(text.encode())
                tar.addfile(info, io.BytesIO(text.encode()))
            for m in members or []:
                tar.addfile(m)
        if skills:
            with tarfile.open(src / "files" / "skills.tar", "w") as tar:
                for name, text in skills.items():
                    info = tarfile.TarInfo(name)
                    info.size = len(text.encode())
                    tar.addfile(info, io.BytesIO(text.encode()))
        stop = threading.Event()
        threading.Thread(target=self.app, args=(stop,), daemon=True).start()
        popen = subprocess.Popen
        try:
            with mock.patch.object(self.runner, "kill_user"), mock.patch.object(self.runner.os, "chown"), \
                    mock.patch.object(self.runner.subprocess, "Popen", self.as_ourselves(popen)):
                if during is not None:
                    threading.Thread(target=during, daemon=True).start()
                self.runner.run_agent(0, JOB)
        finally:
            stop.set()
        # Nothing of a run stays but its result.
        self.assertEqual([], os.listdir(self.dir / "work"))
        self.assertEqual([], os.listdir(self.dir / "jobs" / "run"))
        self.assertEqual([], os.listdir(self.dir / "jobs" / "calls"))
        return self.result(JOB)

    def wrote(self) -> dict:
        return json.loads((self.dir / "jobs" / "out" / JOB / "files" / "result.json").read_text())

    def test_a_run_reads_its_job_asks_the_model_through_the_app_and_gives_its_result_back(self):
        r = self.run_agent("success", {"findings.json": '[{"path":"src/app.py","line":1,"severity":"low","title":"t","evidence":"e"}]'})
        self.assertEqual((0, ["result.json"]), (r["exit_code"], r["files"]), r)
        self.assertEqual(1, r["calls"])
        self.assertEqual(("completed", "src/app.py"), (self.wrote()["exit_reason"], self.wrote()["findings"][0]["path"]))
        call = self.asked[0]
        self.assertEqual(("http", "POST", "/v1/chat/completions"), (call["name"], call["args"]["method"], call["args"]["path"]))
        self.assertEqual("a-model", json.loads(call["args"]["body"])["model"])
        self.assertNotIn("authorization", call["args"]["headers"], "the app puts the key it made on the request itself")

    def test_each_exit_code_comes_back_with_the_result_it_wrote(self):
        for scenario, code, reason in (("limit", 4, "max_turns"), ("decision", 3, "needs_decision"), ("blocked", 5, "blocked")):
            with self.subTest(scenario):
                r = self.run_agent(scenario)
                self.assertEqual((code, reason), (r["exit_code"], self.wrote()["exit_reason"]))
                self.runner.shutil.rmtree(self.dir / "jobs" / "out" / JOB)

    def test_an_error_says_why_on_stderr_and_brings_no_result(self):
        r = self.run_agent("error")
        self.assertEqual((1, []), (r["exit_code"], r["files"]))
        self.assertIn("the provider went away", r["stderr"])

    def test_without_the_program_the_run_says_so_and_so_does_the_heartbeat(self):
        self.runner.CODE_ARENA = str(self.dir / "code-arena")
        r = self.run_agent("success")
        self.assertIsNone(r["exit_code"])
        self.assertIn("Code Arena's program is not in it", r["error"])
        with mock.patch.object(self.runner.os, "chown"):
            self.runner.beat()
            self.assertIn("is not in it", json.loads((self.dir / "jobs" / "heartbeat").read_text())["problem"])
            (self.dir / "code-arena").write_text("not to be run")
            self.runner.beat()
            self.assertIn("is not executable", json.loads((self.dir / "jobs" / "heartbeat").read_text())["problem"])
            self.runner.CODE_ARENA = str(FAKE)
            self.runner.beat()
        self.assertNotIn("problem", json.loads((self.dir / "jobs" / "heartbeat").read_text()))

    def test_what_the_app_refuses_the_agent_is_refused_and_another_key_never_reaches_the_app(self):
        def answer(args):
            return {"status": 200 if args["path"] == "/v1/models" else 403, "headers": {}, "body": "{}"}
        self.answer = answer
        self.run_agent("network")
        said = self.wrote()["result"]
        for part in ("account: 403", "mcp: 403", "fetch: 403", "models: 200", "wrong key: 401"):
            self.assertIn(part, said)
        # A request meant for elsewhere (the relay taken for a proxy) carries no key: refused here, and nothing fetched.
        self.assertIn("proxied: 401", said)
        self.assertEqual(1, sum(c["args"]["path"] == "/v1/models" for c in self.asked), "the one with another key was not relayed")

    def test_its_environment_is_clean_and_holds_nothing_but_what_it_needs(self):
        with mock.patch.dict(os.environ, {"DB_PASSWORD": "secret", "ARENA_MCP_URL": "http://elsewhere"}):
            self.run_agent("env")
        names = set(self.wrote()["result"].split("home:")[0].split()) - {"_", "PWD", "OLDPWD", "SHLVL", "LC_CTYPE"}
        self.assertEqual({"PATH", "HOME", "TMPDIR", "LANG", "CODE_ARENA_HOME", "CODE_ARENA_BENCHMARK", "ARENA_URL", "ARENA_GATEWAY_URL", "ARENA_API_KEY", "NO_PROXY",
                          "TOKIO_WORKER_THREADS"}, names)
        self.assertIn("home: 0", self.wrote()["result"], "its home and its settings folder start empty")

    def test_the_code_is_read_only_and_a_link_in_it_is_left_out(self):
        link = tarfile.TarInfo("src/passwd")
        link.type, link.linkname = tarfile.SYMTYPE, "/etc/passwd"
        seen = []
        unpack = self.runner.unpack

        def watched(archive, folder):
            unpack(archive, folder)
            seen.extend(sorted(str(p.relative_to(folder)) for p in Path(folder).rglob("*")))
        with mock.patch.object(self.runner, "unpack", watched):
            self.run_agent("write", members=[link])
        self.assertEqual("new: refused; changed: refused", self.wrote()["result"])
        self.assertEqual(["scenario", "src", "src/app.py"], seen)

    def test_the_skills_it_is_handed_are_where_code_arena_reads_a_persons_own_and_are_not_its_to_change(self):
        r = self.run_agent("skills", skills={"sql-1a2b/SKILL.md": "---\nname: sql-1a2b\n---\nLook.\n", "sql-1a2b/references/more.md": "More."})
        self.assertEqual(0, r["exit_code"], r)
        self.assertEqual("skills: sql-1a2b=---  changed: refused; settings: written", self.wrote()["result"])

    def test_a_run_without_skills_finds_none(self):
        self.run_agent("skills")
        self.assertIn("skills: none", self.wrote()["result"])

    def test_a_file_that_would_land_outside_the_workspace_ends_the_run(self):
        r = self.run_agent("success", {"../outside": "x"})
        self.assertIn("could not run this", r["error"])
        self.assertFalse((self.dir / "work" / "outside").exists())

    def test_a_result_that_is_a_link_is_not_followed(self):
        r = self.run_agent("link")
        self.assertEqual((0, [], ["result.json"]), (r["exit_code"], r["files"], r["skipped_files"]))

    def test_at_its_wall_clock_it_is_told_to_stop_and_writes_what_it_has(self):
        r = self.run_agent("hang", timeout=1)
        self.assertEqual((True, 143, ["result.json"]), (r["timed_out"], r["exit_code"], r["files"]))
        self.assertEqual("stopped", self.wrote()["exit_reason"])

    def test_one_that_does_not_stop_when_told_is_killed(self):
        self.runner.STOP_GRACE = 1
        r = self.run_agent("deaf", timeout=1)
        self.assertEqual((True, -9, []), (r["timed_out"], r["exit_code"], r["files"]))

    def test_it_is_stopped_when_the_app_asks(self):
        def cancel():
            time.sleep(0.7)
            (self.dir / "jobs" / "cancel" / JOB).write_text("")
        r = self.run_agent("hang", during=cancel)
        self.assertEqual((True, False), (r["cancelled"], r["timed_out"]))

    def test_past_its_disk_it_is_stopped(self):
        r = self.run_agent("disk")
        self.assertIn("more than its 50 MB of disk", r["killed"])

    def test_past_its_memory_it_cannot_take_more(self):
        r = self.run_agent("memory", memory_mb=200)
        self.assertNotEqual(0, r["exit_code"])
        self.assertEqual([], r["files"])

    def test_requests_at_once_are_each_answered_and_their_number_has_an_end(self):
        r = self.runner
        r.MOST_REQUESTS = 12
        self.answer = lambda args: {"status": 200, "headers": {}, "body": args["path"]}
        stop = threading.Event()
        with mock.patch.object(r.os, "chown"):
            relay = r.HttpRelay(JOB, KEY)
            threading.Thread(target=self.app, args=(stop,), daemon=True).start()
            said: dict[int, str | int] = {}

            def ask(i):
                q = urllib.request.Request(f"{relay.url}/v1/models/{i}", headers={"Authorization": f"Bearer {KEY}"})
                try:
                    said[i] = urllib.request.urlopen(q, timeout=20).read().decode()
                except urllib.error.HTTPError as ex:
                    said[i] = ex.code
            all_ = [threading.Thread(target=ask, args=(i,)) for i in range(12)]
            for t in all_:
                t.start()
            for t in all_:
                t.join()
            self.assertEqual({i: f"/v1/models/{i}" for i in range(12)}, said)
            ask(99)
            self.assertEqual(429, said[99])
            stop.set()
            relay.close()
