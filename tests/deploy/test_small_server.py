# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
"""
deploy/services/llamacpp/small.sh, run by /bin/sh with a fake llama-server: the embedder's and the reranker's server
waits for its model's file, and runs only while the model is in its working hours (/presets/closed).
"""
from __future__ import annotations

import os
import shutil
import signal
import subprocess
import tempfile
import time
import unittest
from pathlib import Path

SCRIPT = Path(__file__).resolve().parents[2] / "deploy" / "services" / "llamacpp" / "small.sh"

# The fake llama-server: its pid and its arguments, a line each start; TERM ends it, unless FAKE_DIR/stubborn is there.
FAKE = r'''#!/usr/bin/env python3
import os, signal, sys, time
d = os.environ["FAKE_DIR"]
if os.path.exists(os.path.join(d, "stubborn")):
    signal.signal(signal.SIGTERM, signal.SIG_IGN)
with open(os.path.join(d, "starts"), "a") as f:
    f.write(f"{os.getpid()} {' '.join(sys.argv[1:])}\n")
while True:
    time.sleep(0.1)
'''


class SmallServerTests(unittest.TestCase):
    def setUp(self):
        self.dir = Path(tempfile.mkdtemp(prefix="small-"))
        (self.dir / "presets").mkdir()
        self.model = self.dir / "embed.gguf"
        self.model.write_text("gguf")
        server = self.dir / "llama-server"
        server.write_text(FAKE)
        server.chmod(0o755)
        self.proc: subprocess.Popen | None = None
        self.addCleanup(self.cleanup)

    def cleanup(self):
        if self.proc:
            # The script and its server: one session of their own, all of it.
            try:
                os.killpg(self.proc.pid, signal.SIGKILL)
            except ProcessLookupError:
                pass
            self.proc.wait(timeout=10)
            self.proc.stdout.close()
        shutil.rmtree(self.dir, ignore_errors=True)

    def run_small(self, drain: int = 2):
        script = self.dir / "small.sh"
        script.write_text(SCRIPT.read_text().replace("/presets/", f"{self.dir}/presets/").replace("/app/llama-server", f"{self.dir}/llama-server"))
        env = {"PATH": os.environ.get("PATH", "/usr/bin:/bin"), "FAKE_DIR": str(self.dir), "SMALL_TICK": "0.2", "SMALL_DRAIN": str(drain)}
        self.proc = subprocess.Popen(["/bin/sh", str(script), "nomic-embed-text", str(self.model), "--embeddings", "-ngl", "0"], env=env,
                                     stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, start_new_session=True)

    def starts(self) -> list[str]:
        p = self.dir / "starts"
        return p.read_text().splitlines() if p.exists() else []

    def pid(self, start: int) -> int:
        return int(self.starts()[start].split()[0])

    def closed(self, *names: str):
        p = self.dir / "presets" / "closed"
        p.with_suffix(".tmp").write_text("".join(n + "\n" for n in names))
        p.with_suffix(".tmp").replace(p)

    def until(self, check, what: str, seconds: float = 20):
        end = time.time() + seconds
        while time.time() < end:
            if check():
                return
            time.sleep(0.05)
        self.fail(f"not within {seconds} s: {what}")

    @staticmethod
    def gone(pid: int) -> bool:
        try:
            return b"zombie" in Path(f"/proc/{pid}/status").read_bytes().lower()
        except FileNotFoundError:
            return True

    def test_it_runs_the_model_with_its_options_where_nothing_is_closed(self):
        self.run_small()
        self.until(lambda: self.starts(), "llama-server started")
        self.assertEqual(f"-m {self.model} --alias nomic-embed-text --host 0.0.0.0 --port 8080 --embeddings -ngl 0", self.starts()[0].split(" ", 1)[1])

    def test_it_waits_for_the_models_file(self):
        self.model.unlink()
        self.run_small()
        time.sleep(1)
        self.assertEqual([], self.starts())
        self.model.write_text("gguf")
        self.until(lambda: self.starts(), "llama-server started once the file was there")

    def test_it_stops_at_closing_and_starts_at_opening(self):
        # Another model's closing, or a name that only begins alike, is not its own.
        self.closed("qwen", "nomic-embed-text-v2")
        self.run_small()
        self.until(lambda: self.starts(), "llama-server started")
        time.sleep(0.8)
        self.assertFalse(self.gone(self.pid(0)))
        self.closed("nomic-embed-text", "qwen")
        self.until(lambda: self.gone(self.pid(0)), "stopped at closing")
        time.sleep(0.8)
        self.assertEqual(1, len(self.starts()), "not started while closed")
        self.closed("qwen")
        self.until(lambda: len(self.starts()) == 2, "started at opening")

    def test_it_does_not_start_while_closed(self):
        self.closed("nomic-embed-text")
        self.run_small()
        time.sleep(1)
        self.assertEqual([], self.starts())

    def test_a_server_that_ignores_term_is_killed_at_closing(self):
        (self.dir / "stubborn").write_text("")
        self.run_small(drain=1)
        self.until(lambda: self.starts(), "llama-server started")
        self.closed("nomic-embed-text")
        self.until(lambda: self.gone(self.pid(0)), "killed once the drain is over")

    def test_sigterm_ends_it_and_its_server(self):
        self.run_small()
        self.until(lambda: self.starts(), "llama-server started")
        self.proc.send_signal(signal.SIGTERM)
        self.assertEqual(0, self.proc.wait(timeout=15))
        self.until(lambda: self.gone(self.pid(0)), "its server stopped")


if __name__ == "__main__":
    unittest.main()
