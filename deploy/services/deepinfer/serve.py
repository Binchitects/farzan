#!/usr/bin/env python3
# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
"""
DeepInfer's server as the supervisor starts it (services/vllm/supervisor.sh, ENGINE_SERVER=deepinfer). DeepInfer
(github.com/deepseek-ai/DeepInfer) ships offline inference only, so this is the server around it: its engine stepped
in a loop, and DeepSeek's own deepseek-recipe turning requests into tokens and tokens into answers (thinking and tool
calls included).

    serve.py /library/... --max-model-len N --max-num-seqs N --gpu-memory-utilization R \
        --served-model-name NAME --host HOST --port PORT

- The model is a DeepSeek-V4.1-Flash snapshot's folder: the only model DeepInfer runs, on NVIDIA SM100 GPUs.
- One process a GPU of CUDA_VISIBLE_DEVICES (data and expert parallel over all of them), each stepping its own engine;
  requests are given to them in turn. A process that ends takes the server with it, so the supervisor starts it again.
- The key (VLLM_API_KEY, from the supervisor) is asked on every route but /health.
- Text only: a request with an image is refused. A response_format's schema is written into the prompt (the recipe does),
  not enforced by constrained decoding. There is no prefix cache (DeepInfer's release has none).
- No remote model code is run (trust_remote_code stays off).
"""
from __future__ import annotations

import argparse
import hmac
import itertools
import json
import multiprocessing
import os
import queue
import sys
import threading
import time
import uuid
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

#: The largest request body read (a long conversation is a few MB of JSON).
MAX_BODY = 32 * 1024 * 1024
#: How long an answer may go without a token before it is given up.
STALL_SECONDS = 600


class Refused(Exception):
    """A request this server does not answer: its HTTP status and why, in OpenAI's error shape."""

    def __init__(self, status: int, message: str) -> None:
        super().__init__(message)
        self.status = status

    def body(self) -> str:
        kind = "internal_error" if self.status >= 500 else "invalid_request_error"
        return json.dumps({"error": {"message": str(self), "type": kind, "param": None, "code": kind}})


# --- the engine: one process a GPU, each stepping DeepInfer's own loop ------------------------------------------------

def rank_loop(rank: int, ranks: int, gpu: str, opts: dict, inbox, outbox) -> None:
    """One GPU's engine: takes requests and aborts from its inbox, steps, and says each token on the outbox."""
    # Both before DeepInfer (and torch) are imported: they read them then.
    os.environ["CUDA_VISIBLE_DEVICES"] = gpu
    os.environ.setdefault("RANK", "0")
    os.environ.setdefault("WORLD_SIZE", "1")
    os.environ.setdefault("TOKENIZERS_PARALLELISM", "false")
    import numpy as np
    from deepinfer._C.engine import RequestOutput
    from deepinfer.entrypoints.llm import LLM
    from deepinfer.sampling_params import SamplingParams

    engine = LLM(
        model=opts["model"], trust_remote_code=False, expert_parallel_size=ranks, data_parallel_size=ranks, engine_rank=rank,
        max_model_len=opts["max_model_len"], max_num_seqs=opts["max_num_seqs"], max_num_batched_tokens=min(32768, opts["max_model_len"]),
        gpu_memory_utilization=opts["gpu_memory_utilization"], chunked_prefill=True, decode_sequence=False, lookahead_tokens=1,
    ).llm_engine
    outbox.put(("ready", rank, engine.eos_id))
    while True:
        while True:
            try:
                what, request_id, *rest = inbox.get_nowait()
            except queue.Empty:
                break
            try:
                if what == "abort":
                    engine.abort_request(request_id)
                    continue
                tokens, sampling = rest
                engine.add_request(user_id="0", request_id=request_id, sampling_params=SamplingParams(**sampling),
                                   prompt_token_ids=np.asarray(tokens, dtype=np.int32))
            except Exception as e:  # one request's fault never ends the engine
                outbox.put(("failed", request_id, f"{type(e).__name__}: {e}"))
        # has_unfinished_requests is collective over the ranks: each calls it on every turn of its loop.
        outputs = engine.step() if engine.has_unfinished_requests() else engine.flush_inflight_reqs()
        for raw in outputs:
            out = RequestOutput.clone(raw)
            outbox.put(("token", out.request_id, out.token_id, out.finished, out.finish_reason))
        if len(outputs) == 0:
            time.sleep(0.002)


class Ranks:
    """The engine processes, and each running request's answers as they come."""

    def __init__(self, opts: dict, gpus: list[str], loop=rank_loop) -> None:
        context = multiprocessing.get_context("spawn")
        self.outbox = context.Queue()
        self.inboxes = [context.Queue() for _ in gpus]
        self.processes = [
            context.Process(target=loop, args=(i, len(gpus), gpu, opts, self.inboxes[i], self.outbox), daemon=True)
            for i, gpu in enumerate(gpus)
        ]
        self.eos_id: int | None = None
        self.ready = threading.Event()
        self.running: dict[str, tuple[int, queue.Queue]] = {}
        self.lock = threading.Lock()
        self.turn = itertools.cycle(range(len(gpus)))

    def start(self) -> None:
        for p in self.processes:
            p.start()
        threading.Thread(target=self._route, daemon=True).start()
        threading.Thread(target=self._watch, daemon=True).start()

    def _route(self) -> None:
        ready = 0
        while True:
            what, key, *rest = self.outbox.get()
            if what == "ready":
                self.eos_id = rest[0]
                ready += 1
                if ready == len(self.processes):
                    self.ready.set()
                continue
            with self.lock:
                entry = self.running.get(key)
            if entry:
                entry[1].put((what, *rest))

    def _watch(self) -> None:
        while all(p.is_alive() for p in self.processes):
            time.sleep(1)
        print("serve.py: an engine process ended; stopping", file=sys.stderr, flush=True)
        os._exit(1)

    def submit(self, request_id: str, tokens: list[int], sampling: dict) -> queue.Queue:
        answers: queue.Queue = queue.Queue()
        with self.lock:
            rank = next(self.turn)
            self.running[request_id] = (rank, answers)
        self.inboxes[rank].put(("add", request_id, tokens, sampling))
        return answers

    def release(self, request_id: str, abort: bool) -> None:
        with self.lock:
            entry = self.running.pop(request_id, None)
        if entry and abort:
            self.inboxes[entry[0]].put(("abort", request_id))

    def count(self) -> int:
        with self.lock:
            return len(self.running)


# --- the answers: DeepSeek's recipe, from a request to tokens and from tokens to a response ---------------------------

class Answers:
    def __init__(self, recipe, engine, tokenizer, served: str, context: int) -> None:
        self.recipe, self.engine, self.tokenizer, self.served, self.context = recipe, engine, tokenizer, served, context
        self.options = recipe.ConversionOptions().with_model_alias(served, recipe.ModelVersion.DeepseekV41Flash)
        self.encoding = recipe.DeepseekV41Encoding().with_tokenizer(tokenizer)

    def prepare(self, body: bytes) -> tuple:
        """The converted request, its prompt's tokens and how they are to be sampled; Refused says why not."""
        r = self.recipe
        try:
            request = r.ChatCompletionRequest(body)
            converted = request.convert(self.options)
            if self.encoding.render_conversation(converted.conversation).image_sources:
                raise Refused(400, "This model takes no images on DeepInfer here.")
            tokens = self.encoding.encode(converted.conversation)
            max_tokens = converted.resolve_max_tokens(len(tokens), self.context)
        except Refused:
            raise
        except r.ConversionError as e:
            error, said = Refused(e.status_code, str(e)), e.body
            error.body = lambda: said  # the recipe's own error, as DeepSeek's API says it
            raise error from e
        except ValueError as e:
            raise Refused(400, str(e)) from e
        o = converted.inference_options
        sampling = {"max_tokens": max_tokens, "temperature": 1.0 if o.temperature is None else o.temperature,
                    "top_p": 1.0 if o.top_p is None else o.top_p, "seq_seed": o.seed}
        return converted, tokens, sampling

    def respond(self, converted, tokens: list[int], sampling: dict):
        """The response in parts: SSE frames when the request streams, else its one JSON body."""
        r = self.recipe
        request_id = f"chatcmpl-{uuid.uuid4().hex}"
        generator = r.ChatCompletionRequest.chunk_generator(converted, request_id, self.served)
        processor = r.StreamProcessor(generator, converted.parsing_options, self.tokenizer)
        whole = None if converted.stream else r.ChatCompletionResponse(request_id, self.served, int(time.time()), 0, 0)
        answers = self.engine.submit(request_id, tokens, sampling)
        done = False

        def push(chunk):
            for out in processor.push(chunk):
                if whole is None:
                    yield f"data: {out.to_json()}\n\n"
                else:
                    whole.accumulate(out)

        try:
            yield from push(r.InferenceChunk.ready(prompt_usage=r.PromptUsage(prompt_tokens=len(tokens))))
            # A stop sequence ends the processor before the engine does.
            while not done and not processor.finished:
                try:
                    what, *rest = answers.get(timeout=STALL_SECONDS)
                except queue.Empty:
                    raise Refused(500, "The engine stopped answering.") from None
                if what == "failed":
                    raise Refused(500, rest[0])
                token, finished, reason = rest
                if not (finished and token == self.engine.eos_id):
                    yield from push(r.InferenceChunk.tokens([token]))
                if finished and not processor.finished:
                    done = True
                    yield from push(r.InferenceChunk.finish(
                        r.InferenceFinishReason.Length if "length" in reason.lower() else r.InferenceFinishReason.Stop))
            for out in processor.finish():
                if whole is None:
                    yield f"data: {out.to_json()}\n\n"
                else:
                    whole.accumulate(out)
            yield "data: [DONE]\n\n" if whole is None else whole.to_json()
        finally:
            # A stop sequence, a fault or a caller gone leaves the engine generating: stop it.
            self.engine.release(request_id, abort=not done)
            processor.close()


# --- HTTP --------------------------------------------------------------------------------------------------------------

def handler(answers: Answers, key: str, ready):
    engine, served = answers.engine, answers.served

    class Handler(BaseHTTPRequestHandler):
        def log_message(self, *args) -> None:  # no request lines: a log never holds what was asked
            pass

        def say(self, status: int, body: str, content_type: str = "application/json") -> None:
            data = body.encode()
            self.send_response(status)
            self.send_header("Content-Type", content_type)
            self.send_header("Content-Length", str(len(data)))
            self.end_headers()
            self.wfile.write(data)

        def allowed(self) -> bool:
            if not key or hmac.compare_digest(self.headers.get("Authorization", "").encode(), f"Bearer {key}".encode()):
                return True
            self.say(401, Refused(401, "The key is missing or wrong.").body())
            return False

        def do_GET(self) -> None:
            path = self.path.split("?")[0]
            if path == "/health":
                self.say(200 if ready.is_set() else 503, json.dumps({"status": "ok" if ready.is_set() else "loading"}))
            elif not self.allowed():
                return
            elif path == "/v1/models":
                self.say(200, json.dumps({"object": "list", "data": [
                    {"id": served, "object": "model", "owned_by": "deepinfer", "max_model_len": answers.context}]}))
            elif path == "/metrics":
                # vLLM's names, which the app reads for the engine's load.
                self.say(200, f"vllm:num_requests_running {engine.count()}\nvllm:num_requests_waiting 0\n", "text/plain; version=0.0.4")
            else:
                self.say(404, Refused(404, "Not found.").body())

        def do_POST(self) -> None:
            if not self.allowed():
                return
            if self.path.split("?")[0] != "/v1/chat/completions":
                self.say(404, Refused(404, "Not found.").body())
                return
            parts = None
            try:
                length = int(self.headers.get("Content-Length") or 0)
                if not 0 < length <= MAX_BODY:
                    raise Refused(413 if length > MAX_BODY else 400, "The request's body is missing or too large.")
                if not ready.is_set():
                    raise Refused(503, "The model is still loading.")
                converted, tokens, sampling = answers.prepare(self.rfile.read(length))
                parts = answers.respond(converted, tokens, sampling)
                if not converted.stream:
                    self.say(200, "".join(parts))
                    return
                first = next(parts)
                self.send_response(200)
                self.send_header("Content-Type", "text/event-stream")
                self.send_header("Cache-Control", "no-cache")
                self.end_headers()
                try:
                    for part in itertools.chain([first], parts):
                        self.wfile.write(part.encode())
                        self.wfile.flush()
                except Refused as e:
                    self.wfile.write(f"data: {e.body()}\n\n".encode())
            except Refused as e:
                self.say(e.status, e.body())
            except (BrokenPipeError, ConnectionResetError):
                pass
            finally:
                if parts is not None:
                    parts.close()

    return Handler


def arguments(argv: list[str]) -> argparse.Namespace:
    p = argparse.ArgumentParser(prog="serve.py")
    p.add_argument("model")
    p.add_argument("--served-model-name", required=True)
    p.add_argument("--host", default="0.0.0.0")
    p.add_argument("--port", type=int, required=True)
    p.add_argument("--max-model-len", type=int, default=32768)
    p.add_argument("--max-num-seqs", type=int, default=64)
    p.add_argument("--gpu-memory-utilization", type=float, default=0.85)
    return p.parse_args(argv)


def main(argv: list[str]) -> int:
    a = arguments(argv)
    gpus = [g.strip() for g in os.environ.get("CUDA_VISIBLE_DEVICES", "0").split(",") if g.strip()]
    key = os.environ.pop("VLLM_API_KEY", "")
    os.environ.setdefault("HF_HUB_OFFLINE", "1")
    import deepseek_recipe as recipe

    tokenizer = recipe.Tokenizer.from_file(os.path.join(a.model, "tokenizer.json"))
    engine = Ranks({"model": a.model, "max_model_len": a.max_model_len, "max_num_seqs": a.max_num_seqs,
                    "gpu_memory_utilization": a.gpu_memory_utilization}, gpus)
    engine.start()
    answers = Answers(recipe, engine, tokenizer, a.served_model_name, a.max_model_len)
    server = ThreadingHTTPServer((a.host, a.port), handler(answers, key, engine.ready))
    server.daemon_threads = True
    print(f"serve.py: DeepInfer for {a.served_model_name} on GPUs {','.join(gpus)}, port {a.port}", flush=True)
    server.serve_forever()
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
