# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
"""
The server Arena puts around DeepInfer (deploy/services/deepinfer/serve.py), with a stand-in for its engine and for
deepseek-recipe: neither DeepInfer (SM100 GPUs) nor the recipe is needed to run this.
"""
from __future__ import annotations

import importlib.util
import json
import queue
import threading
import unittest
import urllib.error
import urllib.request
from http.server import ThreadingHTTPServer
from types import SimpleNamespace

from support import REPO

spec = importlib.util.spec_from_file_location("deepinfer_serve", REPO / "deploy" / "services" / "deepinfer" / "serve.py")
serve = importlib.util.module_from_spec(spec)
spec.loader.exec_module(serve)

EOS = 0


class ConversionError(Exception):
    status_code = 400
    body = '{"error":{"message":"too long"}}'


class Chunk(SimpleNamespace):
    def to_json(self) -> str:
        return json.dumps(vars(self))


class Processor:
    """Tokens are their own text; the token 99 plays a stop sequence."""

    def __init__(self, generator, options, tokenizer) -> None:
        self.finished = self.closed = False

    def push(self, chunk):
        if chunk.kind == "tokens":
            if chunk.ids == [99]:
                self.finished = True
                return [Chunk(finish="stop")]
            return [Chunk(text=str(chunk.ids[0]))]
        if chunk.kind == "finish":
            self.finished = True
            return [Chunk(finish=chunk.reason)]
        return []

    def finish(self):
        return []

    def close(self) -> None:
        self.closed = True


class Whole:
    def __init__(self, *args) -> None:
        self.chunks = []

    def accumulate(self, chunk) -> None:
        self.chunks.append(vars(chunk))

    def to_json(self) -> str:
        return json.dumps(self.chunks)


class Request:
    chunk_generator = staticmethod(lambda *args: None)

    def __init__(self, body: bytes) -> None:
        self.data = json.loads(body)

    def convert(self, options):
        d = self.data
        return SimpleNamespace(
            conversation=d, stream=d.get("stream", False), parsing_options=None,
            inference_options=SimpleNamespace(temperature=d.get("temperature"), top_p=None, seed=None),
            resolve_max_tokens=lambda prompt, context: self.resolve(prompt, context))

    def resolve(self, prompt: int, context: int) -> int:
        if prompt >= context:
            raise ConversionError()
        return self.data.get("max_tokens", context - prompt)


class Encoding:
    def with_tokenizer(self, tokenizer):
        return self

    def render_conversation(self, conversation):
        return SimpleNamespace(image_sources=["x"] if conversation.get("image") else [])

    def encode(self, conversation):
        return [1] * conversation.get("prompt", 3)


class Options:
    def with_model_alias(self, name, version):
        return self


recipe = SimpleNamespace(
    ConversionOptions=Options, ModelVersion=SimpleNamespace(DeepseekV41Flash=1), DeepseekV41Encoding=Encoding,
    ChatCompletionRequest=Request, ChatCompletionResponse=Whole, StreamProcessor=Processor, ConversionError=ConversionError,
    PromptUsage=lambda **kw: kw, InferenceFinishReason=SimpleNamespace(Stop="stop", Length="length"),
    InferenceChunk=SimpleNamespace(ready=lambda **kw: Chunk(kind="ready"), tokens=lambda ids: Chunk(kind="tokens", ids=ids),
                                   finish=lambda reason: Chunk(kind="finish", reason=reason)))


class Engine:
    """Answers each request with the tokens its test set, and keeps what it was asked."""

    eos_id = EOS

    def __init__(self) -> None:
        self.script = [(5, False, ""), (7, False, ""), (EOS, True, "stop")]
        self.submitted: list = []
        self.released: list = []

    def submit(self, request_id, tokens, sampling):
        self.submitted.append((tokens, sampling))
        answers: queue.Queue = queue.Queue()
        for token, finished, reason in self.script:
            answers.put(("token", token, finished, reason))
        return answers

    def release(self, request_id, abort):
        self.released.append(abort)

    def count(self):
        return 2


class Server(unittest.TestCase):
    def setUp(self) -> None:
        self.engine, self.ready = Engine(), threading.Event()
        self.ready.set()
        answers = serve.Answers(recipe, self.engine, object(), "flash", 64)
        self.httpd = ThreadingHTTPServer(("127.0.0.1", 0), serve.handler(answers, "secret", self.ready))
        threading.Thread(target=self.httpd.serve_forever, daemon=True).start()
        self.addCleanup(self.httpd.server_close)
        self.addCleanup(self.httpd.shutdown)

    def ask(self, path: str, body: dict | None = None, key: str | None = "secret"):
        request = urllib.request.Request(f"http://127.0.0.1:{self.httpd.server_port}{path}",
                                         data=None if body is None else json.dumps(body).encode(),
                                         headers={"Authorization": f"Bearer {key}"} if key else {})
        try:
            with urllib.request.urlopen(request, timeout=10) as response:
                return response.status, response.read().decode()
        except urllib.error.HTTPError as e:
            return e.code, e.read().decode()

    def test_health_needs_no_key_and_everything_else_does(self) -> None:
        self.assertEqual(self.ask("/health", key=None)[0], 200)
        self.assertEqual(self.ask("/v1/models", key=None)[0], 401)
        self.assertEqual(self.ask("/v1/chat/completions", {}, key="wrong")[0], 401)
        status, body = self.ask("/v1/models")
        self.assertEqual((status, json.loads(body)["data"][0]["id"]), (200, "flash"))
        self.assertIn("vllm:num_requests_running 2", self.ask("/metrics")[1])

    def test_loading_is_said_and_nothing_is_answered_before(self) -> None:
        self.ready.clear()
        self.assertEqual(self.ask("/health", key=None)[0], 503)
        self.assertEqual(self.ask("/v1/chat/completions", {})[0], 503)
        self.assertFalse(self.engine.submitted)

    def test_a_whole_answer_leaves_the_end_token_out(self) -> None:
        status, body = self.ask("/v1/chat/completions", {"max_tokens": 9, "temperature": 0.2})
        self.assertEqual(status, 200)
        self.assertEqual(json.loads(body), [{"text": "5"}, {"text": "7"}, {"finish": "stop"}])
        tokens, sampling = self.engine.submitted[0]
        self.assertEqual((tokens, sampling["max_tokens"], sampling["temperature"]), ([1, 1, 1], 9, 0.2))
        self.assertEqual(self.engine.released, [False])

    def test_an_answer_streams_and_ends_with_done(self) -> None:
        self.engine.script = [(5, False, ""), (8, True, "length")]
        status, body = self.ask("/v1/chat/completions", {"stream": True})
        self.assertEqual(status, 200)
        self.assertEqual([line for line in body.split("\n") if line],
                         ['data: {"text": "5"}', 'data: {"text": "8"}', 'data: {"finish": "length"}', "data: [DONE]"])

    def test_a_stop_sequence_aborts_the_engine(self) -> None:
        self.engine.script = [(5, False, ""), (99, False, ""), (6, False, "")]
        status, body = self.ask("/v1/chat/completions", {})
        self.assertEqual((status, json.loads(body)), (200, [{"text": "5"}, {"finish": "stop"}]))
        self.assertEqual(self.engine.released, [True])

    def test_what_it_cannot_answer_is_refused_before_the_engine(self) -> None:
        self.assertEqual(self.ask("/v1/chat/completions", {"image": True})[0], 400)
        status, body = self.ask("/v1/chat/completions", {"prompt": 100})
        self.assertEqual(status, 400)
        self.assertIn("too long", body)
        self.assertFalse(self.engine.submitted)

    def test_ranks_give_requests_in_turn_and_abort_where_they_went(self) -> None:
        ranks = serve.Ranks({}, ["0", "1"])
        ranks.submit("a", [1], {})
        ranks.submit("b", [2], {})
        self.assertEqual(ranks.inboxes[0].get(timeout=5)[:2], ("add", "a"))
        self.assertEqual(ranks.inboxes[1].get(timeout=5)[:2], ("add", "b"))
        ranks.release("b", abort=True)
        ranks.release("a", abort=False)
        self.assertEqual(ranks.inboxes[1].get(timeout=5)[:2], ("abort", "b"))
        self.assertEqual(ranks.count(), 0)


if __name__ == "__main__":
    unittest.main()
