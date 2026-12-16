# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
"""
Triage at scale: events tagged by a cascade, so the decision model reads only what nothing cheaper can answer.

    event -> fingerprint (numbers, ids, addresses masked: "disk 91% on node-17" and "disk 88% on node-04" are one)
          -> decision cache      one answer per fingerprint, however many events carry it
          -> fast classifier     a Naive Bayes the decision model's own answers teach, used only where it is sure
          -> decision model      Laya, in batches; its answers fill the cache and teach the classifier
          -> route               "auto" when every answer is sure enough, else "review"

A fraction of what the classifier answers is also put to the decision model (the audit): their agreement is measured,
and the classifier is paused while it falls under the target, so a classifier that drifts cannot tag silently.
The decision model on a CPU answers a few events a second: past what it can read now, events wait in a bounded queue
("pending", route review) and are read in the background, so a repeat of them is a cache hit. Standard library only.
"""
from __future__ import annotations

import hashlib
import json
import math
import os
import re
import sys
import threading
import time
from collections import OrderedDict, deque

MASKS = [
    (re.compile(r"\b[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\b", re.I), "<uuid>"),
    (re.compile(r"\b\d{4}-\d{2}-\d{2}[t ]\d{2}:\d{2}(:\d{2}(\.\d+)?)?(z|[+-]\d{2}:?\d{2})?\b", re.I), "<time>"),
    (re.compile(r"\b\d{1,3}(\.\d{1,3}){3}(:\d+)?\b"), "<ip>"),
    (re.compile(r"\b(?:[0-9a-f]{1,4}:){3,7}[0-9a-f]{1,4}\b", re.I), "<ip>"),
    (re.compile(r"\b0x[0-9a-f]+\b|\b[0-9a-f]{12,}\b", re.I), "<hex>"),
    (re.compile(r"\b[\w.+-]+@[\w-]+(\.[\w-]+)+\b"), "<email>"),
    (re.compile(r"\b[a-z]+[-_]\d+\b", re.I), "<name>"),
    (re.compile(r"\d+(\.\d+)?"), "<n>"),
]
WORD = re.compile(r"[a-z<][a-z0-9<>_]*", re.I)
MAX_FEATURES = 96
# The most distinct features a question's classifier keeps: a stream of ever new words must not grow it without end.
MAX_VOCAB = 400_000


def mask(text: str) -> str:
    """The text with what changes from one event to the next (times, numbers, ids, addresses) replaced by a name."""
    out = text.lower()
    for pattern, name in MASKS:
        out = pattern.sub(name, out)
    return " ".join(out.split())


def fingerprint(text: str) -> str:
    return hashlib.blake2b(mask(text).encode(), digest_size=12).hexdigest()


def features(masked: str) -> list[str]:
    words = WORD.findall(masked)
    grams = words + [a + " " + b for a, b in zip(words, words[1:])]
    return grams[:MAX_FEATURES]


class Lru:
    """A bounded, thread-safe map: the least recently used goes first."""

    def __init__(self, limit: int):
        self.limit, self.data, self.lock = limit, OrderedDict(), threading.Lock()
        self.hits = self.misses = 0

    def get(self, key):
        with self.lock:
            if key in self.data:
                self.data.move_to_end(key)
                self.hits += 1
                return self.data[key]
            self.misses += 1
            return None

    def put(self, key, value) -> None:
        with self.lock:
            self.data[key] = value
            self.data.move_to_end(key)
            while len(self.data) > self.limit:
                self.data.popitem(last=False)

    def __len__(self) -> int:
        return len(self.data)


class Fast:
    """A Naive Bayes per question, taught by the decision model's sure answers; it answers only when it is surer still."""

    def __init__(self, questions: dict, min_train: int, min_class: int, sure: float):
        self.questions, self.min_train, self.min_class, self.sure = questions, min_train, min_class, sure
        self.lock = threading.Lock()
        self.classes: dict[str, list[str]] = {}
        self.prior: dict[str, dict[str, int]] = {}
        self.counts: dict[str, dict[str, dict[str, int]]] = {}
        self.totals: dict[str, dict[str, int]] = {}
        self.taught: dict[str, int] = {}
        for qid, q in questions.items():
            if q["type"] == "choice":
                self.classes[qid] = list(q["criteria"])
            elif q["type"] == "noul":
                self.classes[qid] = ["yes", "no"]
            else:
                continue  # a score has levels no count answers: the decision model reads it
            self.prior[qid] = {c: 0 for c in self.classes[qid]}
            self.counts[qid] = {}
            self.totals[qid] = {c: 0 for c in self.classes[qid]}
            self.taught[qid] = 0

    def covers(self) -> bool:
        """Whether the classifier can answer every question of the workflow (a score is never its)."""
        return len(self.classes) == len(self.questions)

    @staticmethod
    def label(q: dict, answer: dict) -> tuple[str | None, float]:
        """A decision-model answer as (class, probability), or (None, 0) when it has none."""
        if q["type"] == "choice":
            probs = answer.get("probabilities") or {}
            name = answer.get("choice")
            return (name, float(probs.get(name, 0))) if name else (None, 0.0)
        if q["type"] == "noul":
            p = float(answer.get("noul", 0.5))
            return ("yes", p) if p >= 0.5 else ("no", 1 - p)
        return None, 0.0

    def teach(self, masked: str, answers: dict, floor: float) -> None:
        feats = set(features(masked))
        with self.lock:
            for qid, cls in self.classes.items():
                if qid not in answers:
                    continue
                name, p = self.label(self.questions[qid], answers.get(qid) or {})
                if name not in cls or p < floor:
                    continue
                self.prior[qid][name] += 1
                self.taught[qid] += 1
                table, total = self.counts[qid], self.totals[qid]
                for f in feats:
                    row = table.get(f)
                    if row is None:
                        if len(table) >= MAX_VOCAB:
                            continue
                        row = table[f] = {}
                    row[name] = row.get(name, 0) + 1
                    total[name] += 1

    def ready(self) -> bool:
        with self.lock:
            return self.covers() and all(
                self.taught[q] >= self.min_train and sum(1 for n in self.prior[q].values() if n >= self.min_class) >= 2 for q in self.classes
            )

    def predict(self, masked: str) -> dict | None:
        """Every question's (class, probability) when the classifier is sure of all of them; else None."""
        feats = features(masked)
        out = {}
        with self.lock:
            for qid, cls in self.classes.items():
                prior, table, total = self.prior[qid], self.counts[qid], self.totals[qid]
                n = sum(prior.values()) or 1
                vocab = len(table) + 1
                logs = {}
                for c in cls:
                    lp = math.log((prior[c] + 1) / (n + len(cls)))
                    denom = total[c] + vocab
                    for f in feats:
                        lp += math.log(((table.get(f) or {}).get(c, 0) + 1) / denom)
                    logs[c] = lp
                top = max(logs.values())
                z = sum(math.exp(v - top) for v in logs.values())
                probs = {c: math.exp(v - top) / z for c, v in logs.items()}
                best = max(probs, key=probs.get)
                if probs[best] < self.sure:
                    return None
                out[qid] = (best, probs)
        return out


class Workflow:
    """A named set of typed questions, how sure an answer must be to need no review, and what has been learnt for it."""

    def __init__(self, name: str, questions: dict, version: int, route_at: float = 0.85, fast_sure: float = 0.97,
                 min_train: int = 200, min_class: int = 5, audit: float = 0.02, agree: float = 0.97, cache: int = 200_000):
        self.name, self.questions, self.version = name, questions, version
        self.route_at, self.audit, self.agree = route_at, audit, agree
        # As defined, for the copy on disk.
        self.opts = {"route_at": route_at, "fast_sure": fast_sure, "min_train": min_train, "min_class": min_class, "audit": audit,
                     "agree": agree, "cache": cache}
        self.cache = Lru(cache)
        self.fast = Fast(questions, min_train, min_class, fast_sure)
        self.audits: deque[bool] = deque(maxlen=200)
        self.paused_until = 0.0
        self.counts = {"cache": 0, "fast": 0, "model": 0, "pending": 0, "review": 0, "auto": 0}
        self.lock = threading.Lock()

    def fast_on(self) -> bool:
        return time.time() >= self.paused_until and self.fast.ready()

    def audited(self, agrees: bool) -> None:
        with self.lock:
            self.audits.append(agrees)
            if len(self.audits) >= 50 and sum(self.audits) / len(self.audits) < self.agree:
                # The classifier disagrees with the decision model too often: it only learns for ten minutes.
                self.paused_until = time.time() + 600
                self.audits.clear()

    def summary(self) -> dict:
        with self.lock:
            agreement = round(sum(self.audits) / len(self.audits), 4) if self.audits else None
            return {"name": self.name, "version": self.version, "questions": list(self.questions), "route_at": self.route_at,
                    "cache_entries": len(self.cache), "cache_hits": self.cache.hits, "cache_misses": self.cache.misses,
                    "fast_ready": self.fast.ready(), "fast_taught": dict(self.fast.taught), "fast_paused": time.time() < self.paused_until,
                    "fast_agreement": agreement, "audits": len(self.audits), "answered": dict(self.counts)}


def route_of(answers: dict, route_at: float) -> str:
    """auto when every answer's probability reaches route_at, else review."""
    for a in answers.values():
        p = a.get("p")
        if p is None or p < route_at:
            return "review"
    return "auto"


def right_answer(q: dict, got, want) -> bool:
    """Whether an answer is the known one: a score's is the nearest level (0 is the lowest)."""
    if got is None:
        return False
    if q["type"] == "score":
        return int(got + 0.5) == want
    return got == want


def tidy(questions: dict, raw: dict) -> dict:
    """The decision model's answers as {question: {answer, p, confidence, probabilities}} (a score's answer is its level)."""
    out = {}
    for qid, q in questions.items():
        a = raw.get(qid) or {}
        if q["type"] == "choice":
            name = a.get("choice")
            p = (a.get("probabilities") or {}).get(name)
            out[qid] = {"answer": name, "p": p, "probabilities": a.get("probabilities")}
        elif q["type"] == "noul":
            p = a.get("noul")
            out[qid] = {"answer": None if p is None else p >= 0.5, "p": None if p is None else max(p, 1 - p), "yes": p}
        else:
            probs = a.get("probabilities") or []
            out[qid] = {"answer": a.get("score"), "p": max(probs) if probs else None, "probabilities": probs}
        if "confidence" in a:
            out[qid]["confidence"] = a["confidence"]
    return out


class Triage:
    """The workflows, the cascade, and the queue the decision model reads in the background."""

    def __init__(self, read_batch, queue_max: int = 20_000, batch: int = 32, model_items: int = 64, directory: str | None = None):
        # read_batch(states, questions, checkpoint) -> a decision-model result per state (Laya's predict_batch).
        self.read_batch, self.batch, self.model_items, self.directory = read_batch, batch, model_items, directory
        self.workflows: dict[str, Workflow] = {}
        self.lock = threading.Lock()
        self.queue: deque = deque()
        self.queued: set = set()
        self.queue_max = queue_max
        self.wake = threading.Event()
        self.started = time.time()
        self.events = 0
        self.dropped = 0
        # What is learnt is written to directory, when it changed since the last write.
        self.changes = self.saved = 0
        self.saving = threading.Lock()

    # -- workflows
    def define(self, name: str, questions: dict, **opts) -> Workflow:
        with self.lock:
            old = self.workflows.get(name)
            same = old is not None and old.questions == questions
            if same and not opts:
                return old
            version = (old.version + 1) if old else 1
            wf = Workflow(name, questions, version, **opts)
            if same and old is not None:
                # The same questions: what was learnt stays (a changed threshold needs no new cache).
                wf.cache, wf.fast = old.cache, old.fast
            self.workflows[name] = wf
            self.changes += 1
            return wf

    def get(self, name: str) -> Workflow | None:
        return self.workflows.get(name)

    # -- the cascade
    def run(self, wf: Workflow, items: list[dict], checkpoint: str = "auto", learn: bool = True) -> list[dict]:
        """One result per item, in order: source (cache, fast, model, pending), route and answers."""
        results: list[dict | None] = [None] * len(items)
        need: dict[str, list[int]] = {}  # fingerprint -> the items waiting for the decision model
        masked_of: dict[str, tuple[str, object]] = {}
        fast_on = wf.fast_on()
        # An audit costs a read of the decision model: a request spends at most a quarter of its reads on them.
        audits_left = max(1, self.model_items // 4) if wf.audit > 0 else 0
        for i, item in enumerate(items):
            state = item["state"]
            flat = state if isinstance(state, str) else json.dumps(state, ensure_ascii=False, sort_keys=True)
            masked = mask(flat)
            fp = hashlib.blake2b(masked.encode(), digest_size=12).hexdigest()
            hit = wf.cache.get(fp)
            if hit is not None:
                results[i] = self.result(wf, item, "cache", hit)
                continue
            if fast_on:
                guess = wf.fast.predict(masked)
                if guess is not None:
                    answers = {q: {"answer": (c == "yes") if wf.questions[q]["type"] == "noul" else c, "p": round(p[c], 4)} for q, (c, p) in guess.items()}
                    audited = audits_left > 0 and int(fp[:4], 16) / 0xFFFF < wf.audit
                    if audited:
                        audits_left -= 1
                    else:
                        results[i] = self.result(wf, item, "fast", answers)
                        continue
                    masked_of.setdefault(fp, (masked, state))
                    need.setdefault(fp, []).append(i)
                    masked_of[fp] = (masked, state, answers) if len(masked_of[fp]) == 2 else masked_of[fp]
                    continue
            masked_of.setdefault(fp, (masked, state))
            need.setdefault(fp, []).append(i)
        # What the decision model reads now: at most model_items fingerprints; the rest wait in the queue.
        now = list(need)[: self.model_items]
        later = list(need)[self.model_items:]
        if now:
            self.read(wf, now, masked_of, need, results, items, checkpoint, learn)
        for fp in later:
            for i in need[fp]:
                results[i] = {"id": items[i].get("id"), "source": "pending", "route": "review", "answers": None}
            wf.counts["pending"] += len(need[fp])
            if learn:
                self.enqueue(wf, fp, masked_of[fp][1], checkpoint)
        self.events += len(items)
        return results  # type: ignore[return-value]

    def result(self, wf: Workflow, item: dict, source: str, answers: dict) -> dict:
        route = route_of(answers, wf.route_at)
        wf.counts[source] += 1
        wf.counts[route] += 1
        return {"id": item.get("id"), "source": source, "route": route, "answers": answers}

    def read(self, wf, fps, masked_of, need, results, items, checkpoint, learn) -> None:
        states = [masked_of[fp][1] for fp in fps]
        raws = self.read_batch(states, wf.questions, checkpoint)
        self.changes += learn
        for fp, raw in zip(fps, raws):
            answers = tidy(wf.questions, raw.get("answers", {}))
            if len(masked_of[fp]) == 3:
                # An audit: the classifier's guess against the decision model's answer.
                guess = masked_of[fp][2]
                # Agreement needs the model to be sure as well: the same answer it would have sent to review is not one.
                agrees = all(answers[q]["answer"] == g["answer"] and (answers[q]["p"] or 0) >= wf.route_at for q, g in guess.items() if q in answers)
                wf.audited(agrees)
            if learn:
                wf.cache.put(fp, answers)
                wf.fast.teach(masked_of[fp][0], raw.get("answers", {}), wf.route_at)
            for i in need[fp]:
                results[i] = self.result(wf, items[i], "model", answers)

    def evaluate(self, wf: Workflow, labelled: list[dict], checkpoint: str = "auto") -> dict:
        """
        The workflow as it is now against events whose tags are known: each is answered from the cache, the classifier or
        the decision model, and counted by source and question. Nothing is learnt, cached or counted in the stats.
        """
        answered: list[tuple[str, dict] | None] = [None] * len(labelled)
        unread = []
        fast_on = wf.fast_on()
        for i, item in enumerate(labelled):
            state = item["state"]
            masked = mask(state if isinstance(state, str) else json.dumps(state, ensure_ascii=False, sort_keys=True))
            hit = wf.cache.get(hashlib.blake2b(masked.encode(), digest_size=12).hexdigest())
            guess = wf.fast.predict(masked) if hit is None and fast_on else None
            if hit is not None:
                answered[i] = ("cache", hit)
            elif guess is not None:
                answered[i] = ("fast", {q: {"answer": (c == "yes") if wf.questions[q]["type"] == "noul" else c, "p": p[c]} for q, (c, p) in guess.items()})
            else:
                unread.append(i)
        started = time.perf_counter()
        for start in range(0, len(unread), self.batch):
            part = unread[start : start + self.batch]
            for i, raw in zip(part, self.read_batch([labelled[i]["state"] for i in part], wf.questions, checkpoint)):
                answered[i] = ("model", tidy(wf.questions, raw.get("answers", {})))
        seconds = time.perf_counter() - started

        sources: dict[str, dict] = {}
        questions: dict[str, dict] = {}
        for item, (source, answers) in zip(labelled, answered):
            row = sources.setdefault(source, {"items": 0, "review": 0, "auto": 0, "auto_right": 0})
            row["items"] += 1
            route = route_of(answers, wf.route_at)
            row[route] += 1
            all_right = True
            for qid, want in item["answers"].items():
                got = answers.get(qid) or {}
                right = right_answer(wf.questions[qid], got.get("answer"), want)
                all_right = all_right and right
                q = questions.setdefault(qid, {"items": 0, "right": 0, "sure": 0, "sure_right": 0})
                q["items"] += 1
                q["right"] += right
                if (got.get("p") or 0) >= wf.route_at:
                    q["sure"] += 1
                    q["sure_right"] += right
            if route == "auto":
                row["auto_right"] += all_right
        for q in questions.values():
            q["accuracy"] = round(q["right"] / q["items"], 4)
            q["sure_accuracy"] = round(q["sure_right"] / q["sure"], 4) if q["sure"] else None
        total = len(labelled)
        auto = sum(r["auto"] for r in sources.values())
        return {"workflow": wf.name, "version": wf.version, "route_at": wf.route_at, "items": total,
                "review_rate": round(1 - auto / total, 4) if total else None,
                "auto_accuracy": round(sum(r["auto_right"] for r in sources.values()) / auto, 4) if auto else None,
                "questions": questions, "sources": sources, "model_reads": len(unread), "model_seconds": round(seconds, 3)}

    def feedback(self, wf: Workflow, labelled: list[dict]) -> int:
        """People's tags ({state, answers: {question: option or true/false}}): sure answers for their fingerprints, and teaching for the classifier."""
        taught = 0
        for item in labelled:
            raw = {}
            for qid, value in item["answers"].items():
                q = wf.questions.get(qid)
                if q is None or q["type"] == "score":
                    continue
                if q["type"] == "choice":
                    raw[qid] = {"choice": value, "probabilities": {value: 1.0}}
                else:
                    raw[qid] = {"noul": 1.0 if value else 0.0}
            if not raw:
                continue
            state = item["state"]
            flat = state if isinstance(state, str) else json.dumps(state, ensure_ascii=False, sort_keys=True)
            masked = mask(flat)
            wf.fast.teach(masked, raw, 0.0)
            if len(raw) == len(wf.questions):
                wf.cache.put(hashlib.blake2b(masked.encode(), digest_size=12).hexdigest(), tidy(wf.questions, raw))
            taught += 1
        self.changes += taught > 0
        return taught

    # -- the queue the decision model reads in the background
    def enqueue(self, wf: Workflow, fp: str, state, checkpoint: str) -> None:
        key = (wf.name, wf.version, fp)
        with self.lock:
            if key in self.queued:
                return
            if len(self.queue) >= self.queue_max:
                self.dropped += 1
                return
            self.queued.add(key)
            self.queue.append((key, state, checkpoint))
        self.wake.set()

    def drain_once(self) -> int:
        """Reads one batch of the queue (those of one workflow and checkpoint); returns how many were read."""
        with self.lock:
            if not self.queue:
                return 0
            first = self.queue[0]
            take = []
            rest = deque()
            while self.queue and len(take) < self.batch:
                entry = self.queue.popleft()
                if entry[0][:2] == first[0][:2] and entry[2] == first[2]:
                    take.append(entry)
                else:
                    rest.append(entry)
            self.queue.extendleft(reversed(rest))
        wf = self.workflows.get(first[0][0])
        try:
            if wf is not None and wf.version == first[0][1]:
                raws = self.read_batch([t[1] for t in take], wf.questions, first[2])
                for (key, state, _), raw in zip(take, raws):
                    flat = state if isinstance(state, str) else json.dumps(state, ensure_ascii=False, sort_keys=True)
                    masked = mask(flat)
                    wf.cache.put(key[2], tidy(wf.questions, raw.get("answers", {})))
                    wf.fast.teach(masked, raw.get("answers", {}), wf.route_at)
                self.changes += 1
        finally:
            with self.lock:
                for key, _, _ in take:
                    self.queued.discard(key)
        return len(take)

    def worker(self) -> None:
        while True:
            try:
                if not self.drain_once():
                    self.wake.wait(5)
                    self.wake.clear()
            except Exception:  # noqa: BLE001 (a bad batch must not stop the worker; its items are dropped from the queue)
                time.sleep(1)

    # -- what is learnt, kept across a restart: one JSON file per workflow (the queue is not kept)
    def save(self) -> bool:
        """Writes every workflow if anything changed; False when it could not (said once in the log, tried again next time)."""
        if not self.directory:
            return True
        with self.saving:
            changes = self.changes
            if changes == self.saved:
                return True
            try:
                for wf in list(self.workflows.values()):
                    with wf.cache.lock:
                        cache = list(wf.cache.data.items())
                    f = wf.fast
                    with f.lock:
                        fast = {"prior": {q: dict(v) for q, v in f.prior.items()}, "totals": {q: dict(v) for q, v in f.totals.items()},
                                "counts": {q: {k: dict(row) for k, row in v.items()} for q, v in f.counts.items()}, "taught": dict(f.taught)}
                    path = os.path.join(self.directory, wf.name + ".json")
                    with open(path + ".new", "w", encoding="utf-8") as out:
                        json.dump({"format": 1, "name": wf.name, "version": wf.version, "questions": wf.questions, "options": wf.opts,
                                   "cache": cache, "fast": fast}, out, ensure_ascii=False, separators=(",", ":"))
                    os.replace(path + ".new", path)  # a stop halfway leaves the last whole copy
            except OSError as e:
                if self.saved >= 0:
                    print(f"laya: triage: what is learnt is not kept ({type(e).__name__} in {self.directory})", file=sys.stderr, flush=True)
                self.saved = -1
                return False
            self.saved = changes
            return True

    def load(self) -> int:
        """The workflows on disk; a file that cannot be read starts clean. Returns how many came back."""
        if not self.directory:
            return 0
        try:
            names = sorted(n for n in os.listdir(self.directory) if n.endswith(".json"))
        except OSError:
            return 0
        for n in names:
            try:
                with open(os.path.join(self.directory, n), encoding="utf-8") as f:
                    kept = json.load(f)
                if kept["format"] != 1 or kept["name"] + ".json" != n:
                    raise ValueError("not this module's file")
                wf = Workflow(kept["name"], kept["questions"], int(kept["version"]), **kept["options"])
                for fp, answers in kept["cache"]:
                    wf.cache.put(fp, answers)
                for part in ("prior", "totals", "counts", "taught"):
                    table = getattr(wf.fast, part)
                    if set(kept["fast"][part]) != set(table):
                        raise ValueError("the classifier does not match the questions")
                    table.update(kept["fast"][part])
                self.workflows[wf.name] = wf
            except (OSError, ValueError, KeyError, TypeError, AttributeError) as e:
                print(f"laya: triage: {n} could not be read ({type(e).__name__}): that workflow starts clean", file=sys.stderr, flush=True)
        return len(self.workflows)

    def saver(self, every: float = 60) -> None:
        while True:
            time.sleep(every)
            self.save()

    def stats(self) -> dict:
        up = max(time.time() - self.started, 1e-9)
        return {"events": self.events, "events_per_second": round(self.events / up, 1), "queue": len(self.queue), "queue_max": self.queue_max,
                "dropped": self.dropped, "workflows": [w.summary() for w in self.workflows.values()]}


def from_env(read_batch) -> Triage:
    triage = Triage(read_batch, queue_max=int(os.environ.get("TRIAGE_QUEUE", "20000")), batch=int(os.environ.get("TRIAGE_BATCH", "32")),
                    model_items=int(os.environ.get("TRIAGE_MODEL_ITEMS", "16")), directory=os.environ.get("TRIAGE_DIR") or None)
    triage.load()
    return triage
