# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
"""
Arena's launcher around Basalt (deploy/services/basalt/serve.py), the fake `basalt serve` (tools/fake-vllm/basalt) and the image's
files (services/basalt.Dockerfile, basalt-build.yml), read and run without a GPU. Basalt itself runs on NVIDIA Blackwell GPUs
only, and this project has none: nothing here ran a real Basalt.
"""
from __future__ import annotations

import importlib.util
import os
import re
import socket
import stat
import subprocess
import sys
import tempfile
import unittest
import urllib.error
import urllib.request
from pathlib import Path

from support import REPO
from test_engine_launchers import no_key_on_any_command_line, wait_json

SERVICES = REPO / "deploy" / "services"
FAKE = REPO / "tools" / "fake-vllm"


def load():
    spec = importlib.util.spec_from_file_location("basalt_serve", SERVICES / "basalt" / "serve.py")
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def free_port() -> int:
    with socket.socket() as s:
        s.bind(("127.0.0.1", 0))
        return s.getsockname()[1]


class BasaltLauncherTests(unittest.TestCase):
    def setUp(self):
        self.serve = load()

    def test_the_pack_is_its_model_the_supervisors_name_its_alias_its_one_gpu_is_given_and_the_key_is_a_file(self):
        args = self.serve.serve_args(["/library/basalt/Qwen4.basalt", "--max-context", "16384", "--max-running", "4", "--served-model-name", "qwen4",
                                      "--host", "0.0.0.0", "--port", "8001"], "1", "/tmp/k/key")
        self.assertEqual(["serve", "--model", "/library/basalt/Qwen4.basalt", "--alias", "qwen4", "--health-loading", "503", "--totals-file", "none",
                          "--max-context", "16384", "--max-running", "4", "--host", "0.0.0.0", "--port", "8001", "--gpu", "1",
                          "--api-key-file", "/tmp/k/key"], args)
        self.assertNotIn("--gpu", self.serve.serve_args(["/library/x.basalt", "--served-model-name", "m", "--port", "8001"], None, None))
        self.assertNotIn("--api-key-file", self.serve.serve_args(["/library/x.basalt", "--served-model-name", "m", "--port", "8001"], None, None))

    def test_a_pack_in_parts_is_given_by_its_first_part_and_what_is_not_a_pack_is_refused(self):
        ok = self.serve.serve_args(["/library/Big-01.basalt", "--served-model-name", "m", "--port", "8001"], None, None)
        self.assertEqual("/library/Big-01.basalt", ok[2])
        for wrong in (["/library/x.gguf", "--served-model-name", "m", "--port", "8001"],
                      ["--served-model-name", "m", "--port", "8001"],
                      ["/library/x.basalt", "--port", "8001"],
                      ["/library/x.basalt", "--served-model-name", "m"],
                      ["/library/x.basalt", "--served-model-name", "m", "--port", "8001", "--api-key", "k"],
                      ["/library/x.basalt", "--served-model-name", "m", "--port", "8001", "--gpu", "0"],
                      ["/library/x.basalt", "--served-model-name", "m", "--port", "8001", "--config", "/data/c.json"]):
            with self.assertRaises(ValueError, msg=wrong):
                self.serve.serve_args(wrong, None, None)

    def test_more_than_one_gpu_is_refused_here(self):
        with self.assertRaises(ValueError):
            self.serve.serve_args(["/library/x.basalt", "--served-model-name", "m", "--port", "8001"], "0,1", None)

    def test_the_fake_basalt_serves_with_the_key_from_its_file_through_the_real_launcher_and_the_file_goes_with_it(self):
        port = free_port()
        model = Path(tempfile.mkdtemp()) / "moe.basalt"
        model.write_bytes(b"BASALTMF")
        env = dict(os.environ, VLLM_API_KEY="the-engine-key", BASALT_CLI=str(FAKE / "basalt"), CUDA_VISIBLE_DEVICES="0", HOME=tempfile.mkdtemp())
        proc = subprocess.Popen([sys.executable, str(SERVICES / "basalt" / "serve.py"), str(model), "--max-context", "8192", "--max-running", "2",
                                 "--served-model-name", "moe", "--host", "127.0.0.1", "--port", str(port)], env=env,
                                stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)
        try:
            said = proc.stdout.readline()
            self.assertNotIn("the-engine-key", said)
            key_file = Path(re.search(r"--api-key-file (\S+)", said).group(1))
            self.assertEqual(0o600, stat.S_IMODE(key_file.stat().st_mode))
            self.assertEqual(0o700, stat.S_IMODE(key_file.parent.stat().st_mode))
            # Ready, as the supervisor reads it: /health needs no key; /v1/* does.
            wait_json(f"http://127.0.0.1:{port}/health")
            with self.assertRaises(urllib.error.HTTPError) as refused:
                urllib.request.urlopen(f"http://127.0.0.1:{port}/v1/models", timeout=2)
            self.assertEqual(401, refused.exception.code)
            refused.exception.close()
            self.assertEqual("moe", wait_json(f"http://127.0.0.1:{port}/v1/models", "the-engine-key")["data"][0]["id"])
            # Its own metrics' names, in Prometheus' text, which the app reads.
            ask = urllib.request.Request(f"http://127.0.0.1:{port}/metrics?format=prometheus", headers={"Accept": "text/plain"})
            with urllib.request.urlopen(ask, timeout=2) as r:
                text = r.read().decode()
            for name in ("basalt_requests_running", "basalt_requests_waiting", "basalt_kv_cache_used_tokens", "basalt_kv_cache_capacity_tokens"):
                self.assertIn(name, text)
            no_key_on_any_command_line(self, "the-engine-key")
        finally:
            proc.terminate()
            proc.wait(15)
            proc.stdout.close()
        self.assertFalse(key_file.exists(), "the key's file goes with the server")


class BasaltImageTests(unittest.TestCase):
    def test_the_image_pins_the_release_its_archives_checksums_and_uv_and_runs_nothing_it_did_not_check(self):
        text = (SERVICES / "basalt.Dockerfile").read_text()
        self.assertRegex(text, r"ARG BASALT_VERSION=0\.\d+\.\d+")
        self.assertEqual(2, len(re.findall(r"ARG BASALT_SHA256_(?:AMD64|ARM64)=[0-9a-f]{64}", text)))
        self.assertIn("sha256sum -c", text)
        self.assertRegex(text, r"ARG UV_VERSION=\d+\.\d+\.\d+")
        self.assertIn("uv sync --frozen", text)
        self.assertRegex(text, r"ARG BASE_IMAGE=nvcr\.io/nvidia/cuda:13\.\d+\.\d+-runtime-ubuntu24\.04")
        # The settings' default is the Dockerfile's.
        settings = (REPO / "deploy" / "settings").read_text()
        self.assertEqual(re.search(r"ARG BASALT_VERSION=(\S+)", text).group(1), re.search(r"^BASALT_VERSION\s*\|[^|]*\|[^|]*\|\s*(\S+)", settings, re.M).group(1))
        build = (REPO / "deploy" / "basalt-build.yml").read_text()
        self.assertIn("dockerfile: basalt.Dockerfile", build)

    def test_the_stack_runs_it_by_its_own_server_off_until_asked_for_with_its_key_never_in_the_compose_file(self):
        compose = (REPO / "deploy" / "docker-compose.yml").read_text()
        block = compose[compose.index("\n  basalt:\n"):compose.index("\n  # Ollama (Admin")]
        self.assertIn("ENGINE_SERVER: basalt", block)
        self.assertIn("profiles: [basalt]", block)
        self.assertIn("ENGINE_KEY: ${ENGINE_KEY}", block)
        self.assertIn("services/basalt:/basalt:ro", block.replace("./", "").replace("./services", "services"))
        features = (REPO / "deploy" / "features").read_text()
        self.assertRegex(features, r"(?m)^basalt\s*\| off \| basalt \| gpu \|")


if __name__ == "__main__":
    unittest.main()
