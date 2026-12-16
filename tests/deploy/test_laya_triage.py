# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
"""deploy/services/laya/triage.py and its routes: the cascade (cache, classifier, decision model, queue), with the decision model stubbed."""
from __future__ import annotations

import importlib.util
import json
import sys
import tempfile
import threading
import unittest
import unittest.mock
import urllib.error
import urllib.request
from http.server import ThreadingHTTPServer
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(REPO / "deploy/services/laya"))
import triage  # noqa: E402

spec = importlib.util.spec_from_file_location("laya_server", REPO / "deploy/services/laya/server.py")
server = importlib.util.module_from_spec(spec)
spec.loader.exec_module(server)

QUESTIONS = {
    "team": {"type": "choice", "instructions": "Which team?", "criteria": {"billing": "invoices", "outage": "service down"}},
    "urgent": {"type": "noul", "instructions": "Within the hour?"},
}


class Stub:
    """A decision model: 'invoice' means billing, anything else an outage; 'down' is urgent. It counts what it read."""

    def __init__(self):
        self.read = 0
        self.calls = 0
        self.lock = threading.Lock()

    def __call__(self, states, questions, checkpoint="auto"):
        with self.lock:
            self.calls += 1
            self.read += len(states)
        out = []
        for s in states:
            text = s if isinstance(s, str) else json.dumps(s)
            team = "billing" if "invoice" in text else "outage"
            other = "outage" if team == "billing" else "billing"
            out.append({"answers": {"team": {"choice": team, "probabilities": {team: 0.95, other: 0.05}, "confidence": 0.9},
                                    "urgent": {"noul": 0.9 if "down" in text else 0.05, "confidence": 0.8}}})
        return out


def tri(stub=None, **opts):
    stub = stub or Stub()
    t = triage.Triage(stub, model_items=opts.pop("model_items", 1000), batch=8)
    t.define("w", QUESTIONS, **opts)
    return t, stub


def event(i, kind="invoice"):
    return {"id": i, "state": f"customer {i} reported {kind} problem at 10.0.0.{i % 250} (order {10000 + i}), service down" if kind == "down" else f"{kind} {i} was wrong for customer-{i}"}


class Fingerprints(unittest.TestCase):
    def test_numbers_ids_addresses_and_times_do_not_make_events_differ(self):
        a = "2026-12-16T10:00:01Z disk 91% on node-17 (10.0.3.4) request 6f9619ff-8b86-d011-b42d-00c04fc964ff"
        b = "2026-12-17T11:22:33Z disk 88% on node-04 (10.9.9.9) request 11111111-2222-3333-4444-555555555555"
        self.assertEqual(triage.fingerprint(a), triage.fingerprint(b))
        self.assertNotEqual(triage.fingerprint(a), triage.fingerprint("memory 91% on node-17"))

    def test_the_mask_names_what_it_replaces(self):
        self.assertEqual("error <n> from <ip> at <time>", triage.mask("Error 500 from 10.1.2.3:8080 at 2026-01-02 03:04:05"))


class Cascade(unittest.TestCase):
    def test_events_of_one_fingerprint_are_read_once_and_the_next_batch_is_all_cache(self):
        t, stub = tri()
        wf = t.get("w")
        first = t.run(wf, [event(i) for i in range(100)])
        self.assertEqual(1, stub.read)  # a hundred events, one fingerprint
        self.assertTrue(all(r["source"] == "model" and r["route"] == "auto" for r in first))
        second = t.run(wf, [event(i) for i in range(100, 200)])
        self.assertEqual(1, stub.read)
        self.assertTrue(all(r["source"] == "cache" for r in second))
        self.assertEqual("billing", second[0]["answers"]["team"]["answer"])

    def test_a_result_keeps_its_id_and_its_place(self):
        t, _ = tri()
        out = t.run(t.get("w"), [{"id": "b", "state": "invoice paid twice"}, {"id": "a", "state": "everything is down"}])
        self.assertEqual(["b", "a"], [r["id"] for r in out])
        self.assertEqual(["billing", "outage"], [r["answers"]["team"]["answer"] for r in out])
        self.assertTrue(out[1]["answers"]["urgent"]["answer"])

    def test_an_unsure_answer_goes_to_review(self):
        t, _ = tri(route_at=0.99)
        out = t.run(t.get("w"), [event(1)])
        self.assertEqual("review", out[0]["route"])

    def test_the_classifier_takes_over_once_taught_and_sure(self):
        t, stub = tri(min_train=20, min_class=3, audit=0)
        wf = t.get("w")
        t.run(wf, [{"id": i, "state": f"{'invoice' if i % 2 else 'outage'} {'down' if i % 3 == 0 else 'slow'} " + "q" * i} for i in range(60)])
        self.assertTrue(wf.fast.ready())
        read = stub.read
        fresh = t.run(wf, [{"id": "n", "state": "invoice slow zebra"}])
        self.assertEqual("fast", fresh[0]["source"])
        self.assertEqual("billing", fresh[0]["answers"]["team"]["answer"])
        self.assertEqual(read, stub.read)

    def test_audited_events_are_read_by_the_decision_model_too(self):
        t, stub = tri(min_train=20, min_class=3, audit=1.0)
        wf = t.get("w")
        t.run(wf, [{"id": i, "state": f"{'invoice' if i % 2 else 'outage'} {'down' if i % 3 == 0 else 'slow'} {'q' * i}"} for i in range(60)])
        read = stub.read
        t.run(wf, [{"id": "n", "state": "invoice slow yak"}])
        self.assertEqual(read + 1, stub.read)
        self.assertEqual(1, wf.summary()["audits"])

    def test_a_classifier_that_disagrees_is_paused(self):
        t, _ = tri()
        wf = t.get("w")
        for _ in range(60):
            wf.audited(False)
        self.assertTrue(wf.summary()["fast_paused"])
        self.assertFalse(wf.fast_on())

    def test_an_audit_the_model_is_unsure_of_is_not_agreement(self):
        t, stub = tri(min_train=20, min_class=3, audit=1.0)
        wf = t.get("w")
        t.run(wf, [{"id": i, "state": f"{'invoice' if i % 2 else 'outage'} {'down' if i % 3 == 0 else 'slow'} {'q' * i}"} for i in range(60)])
        wf.route_at = 0.99  # the same answers as before, now none of them sure enough
        t.run(wf, [{"id": "n", "state": "invoice slow yak"}])
        self.assertEqual(0.0, wf.summary()["fast_agreement"])

    def test_a_score_question_keeps_the_classifier_out(self):
        t, _ = tri()
        scored = dict(QUESTIONS, level={"type": "score", "instructions": "How bad?", "criteria": ["low", "high"]})
        wf = t.define("scored", scored)
        self.assertFalse(wf.fast.covers())
        self.assertFalse(wf.fast.ready())

    def test_what_the_model_cannot_read_now_waits_in_the_queue_and_is_cache_later(self):
        stub = Stub()
        t = triage.Triage(stub, model_items=1, batch=8)
        wf = t.define("w", QUESTIONS)
        out = t.run(wf, [{"id": i, "state": f"{'invoice' if i % 2 else 'outage'} variant {w}"} for i, w in enumerate("abcdef")])
        self.assertEqual(1, sum(r["source"] == "model" for r in out))
        pending = [r for r in out if r["source"] == "pending"]
        self.assertEqual(5, len(pending))
        self.assertTrue(all(r["route"] == "review" and r["answers"] is None for r in pending))
        while t.drain_once():
            pass
        again = t.run(wf, [{"id": 0, "state": "invoice variant b"}])
        self.assertEqual("cache", again[0]["source"])

    def test_a_full_queue_drops_and_says_so(self):
        t = triage.Triage(Stub(), model_items=0, queue_max=2, batch=8)
        wf = t.define("w", QUESTIONS)
        t.run(wf, [{"id": i, "state": f"invoice word{'z' * i}"} for i in range(5)])
        self.assertEqual(2, t.stats()["queue"])
        self.assertEqual(3, t.stats()["dropped"])

    def test_changed_questions_start_clean_and_the_same_ones_keep_what_was_learnt(self):
        t, stub = tri()
        wf = t.get("w")
        t.run(wf, [event(1)])
        same = t.define("w", QUESTIONS, route_at=0.9)
        self.assertEqual(2, same.version)
        self.assertEqual(1, len(same.cache))
        other = t.define("w", {"team": QUESTIONS["team"]})
        self.assertEqual(0, len(other.cache))

    def test_a_cache_of_a_hundred_fingerprints_holds_a_hundred(self):
        lru = triage.Lru(100)
        for i in range(500):
            lru.put(i, i)
        self.assertEqual(100, len(lru))
        self.assertIsNone(lru.get(0))
        self.assertEqual(499, lru.get(499))


class Bounds(unittest.TestCase):
    def test_the_classifier_keeps_at_most_its_vocabulary(self):
        with unittest.mock.patch.object(triage, "MAX_VOCAB", 50):
            fast = triage.Fast(QUESTIONS, 1, 1, 0.9)
            for i in range(100):
                fast.teach(f"word{i} other{i} third{i}", {"team": {"choice": "billing", "probabilities": {"billing": 1.0}}}, 0.0)
        self.assertLessEqual(len(fast.counts["team"]), 50)
        self.assertEqual(100, fast.taught["team"])


class Feedback(unittest.TestCase):
    def test_people_s_tags_answer_their_fingerprint_and_teach_the_classifier(self):
        t, stub = tri(min_train=10, min_class=3, audit=0)
        wf = t.get("w")
        t.feedback(wf, [{"state": f"{'refund' if i % 2 else 'crash'} {'down' if i % 3 == 0 else 'slow'} {'k' * i}", "answers": {"team": "billing" if i % 2 else "outage", "urgent": i % 3 == 0}} for i in range(40)])
        self.assertTrue(wf.fast.ready())
        out = t.run(wf, [{"id": 1, "state": "refund slow nothing seen"}, {"id": 2, "state": "refund slow " + "k" * 5}])
        self.assertEqual(2, len(out))
        self.assertEqual(0, stub.read)
        self.assertEqual("fast", out[0]["source"])

    def test_a_scored_question_is_not_taught_by_people_here(self):
        t, _ = tri()
        scored = dict(QUESTIONS, level={"type": "score", "instructions": "How bad?", "criteria": ["low", "high"]})
        wf = t.define("scored", scored)
        self.assertEqual(1, t.feedback(wf, [{"state": "x", "answers": {"team": "billing", "level": 1}}]))
        self.assertEqual(0, wf.fast.taught["urgent"])


class Evaluate(unittest.TestCase):
    def test_known_tags_are_counted_by_source_and_question_and_nothing_is_learnt(self):
        t, stub = tri()
        wf = t.get("w")
        t.run(wf, [{"id": 1, "state": "invoice paid twice"}])
        before = wf.summary()
        report = t.evaluate(wf, [{"state": "invoice paid twice", "answers": {"team": "billing", "urgent": False}},
                                 {"state": "everything is down", "answers": {"team": "billing", "urgent": True}}])
        self.assertEqual({"cache", "model"}, set(report["sources"]))
        self.assertEqual(1.0, report["questions"]["urgent"]["accuracy"])
        self.assertEqual(0.5, report["questions"]["team"]["accuracy"])
        self.assertEqual(0.5, report["auto_accuracy"])
        self.assertEqual(0.0, report["review_rate"])
        after = wf.summary()
        self.assertEqual((before["cache_entries"], before["answered"], before["fast_taught"]), (after["cache_entries"], after["answered"], after["fast_taught"]))

    def test_a_score_is_right_at_the_nearest_level(self):
        q = {"type": "score"}
        self.assertTrue(triage.right_answer(q, 1.4, 1))
        self.assertFalse(triage.right_answer(q, 1.6, 1))
        self.assertFalse(triage.right_answer(q, None, 0))


class Kept(unittest.TestCase):
    def test_what_was_learnt_comes_back_after_a_restart(self):
        with tempfile.TemporaryDirectory() as d:
            t = triage.Triage(Stub(), model_items=1000, batch=8, directory=d)
            wf = t.define("w", QUESTIONS, min_train=20, min_class=3, audit=0)
            t.run(wf, [{"id": i, "state": f"{'invoice' if i % 2 else 'outage'} {'down' if i % 3 == 0 else 'slow'} {'q' * i}"} for i in range(60)])
            self.assertTrue(t.save())

            stub = Stub()
            again = triage.Triage(stub, model_items=1000, batch=8, directory=d)
            self.assertEqual(1, again.load())
            back = again.get("w")
            self.assertEqual((wf.version, wf.opts, wf.fast.taught, len(wf.cache)), (back.version, back.opts, back.fast.taught, len(back.cache)))
            out = again.run(back, [{"id": "c", "state": "invoice down qqq"}, {"id": "f", "state": "invoice slow zebra"}])
            self.assertEqual(["cache", "fast"], [r["source"] for r in out])
            self.assertEqual(0, stub.read)

    def test_a_broken_file_starts_clean_and_a_folder_that_cannot_be_written_does_not_stop_it(self):
        with tempfile.TemporaryDirectory() as d:
            Path(d, "w.json").write_text('{"format": 1, "name": "w"', encoding="utf-8")
            t = triage.Triage(Stub(), directory=d)
            self.assertEqual(0, t.load())
        t = triage.Triage(Stub(), directory="/nonexistent/triage")
        self.assertEqual(0, t.load())
        t.define("w", QUESTIONS)
        self.assertFalse(t.save())


class Turns(unittest.TestCase):
    def test_a_batch_is_read_a_few_states_a_turn_and_a_waiting_decide_goes_first(self):
        parts, waited = [], []
        decider = server.Decider()

        class Agent:
            def predict_batch(self, states, questions, **_):
                parts.append(len(states))
                if len(parts) == 1:
                    decider.waiting = 1  # a /v1/decide call arrives during the first turn
                    threading.Timer(0.2, lambda: (waited.append(len(parts)), setattr(decider, "waiting", 0))).start()
                return [{"answers": {}} for _ in states]

        decider.agents["english"] = Agent()
        decider.read_batch(["an event"] * (server.TURN * 2 + 1), QUESTIONS, "english")
        self.assertEqual([server.TURN, server.TURN, 1], parts)
        self.assertEqual([1], waited)  # no second turn until the call had gone


class Http(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        decider = server.Decider()
        server.Handler.decider = decider
        server.Handler.triage = triage.Triage(Stub(), model_items=100, batch=8)
        cls.httpd = ThreadingHTTPServer(("127.0.0.1", 0), server.Handler)
        cls.base = f"http://127.0.0.1:{cls.httpd.server_address[1]}"
        threading.Thread(target=cls.httpd.serve_forever, daemon=True).start()

    @classmethod
    def tearDownClass(cls):
        cls.httpd.shutdown()

    def call(self, method, path, body=None):
        data = None if body is None else json.dumps(body).encode()
        req = urllib.request.Request(self.base + path, data=data, method=method, headers={"Content-Type": "application/json"})
        try:
            with urllib.request.urlopen(req, timeout=10) as r:
                return r.status, json.load(r)
        except urllib.error.HTTPError as e:
            return e.code, json.load(e)

    def test_a_workflow_is_put_then_events_are_triaged_and_counted(self):
        status, wf = self.call("PUT", "/v1/triage/workflows/http-flow", {"questions": QUESTIONS, "route_at": 0.9})
        self.assertEqual((200, 1, 0.9), (status, wf["version"], wf["route_at"]))
        status, out = self.call("POST", "/v1/triage", {"workflow": "http-flow", "items": [{"id": 1, "state": "invoice twice"}, {"id": 2, "state": "invoice twice"}]})
        self.assertEqual(200, status)
        self.assertEqual({"model": 2}, out["sources"])
        self.assertEqual(0, out["review"])
        status, stats = self.call("GET", "/v1/triage/stats")
        self.assertEqual(200, status)
        self.assertTrue(any(w["name"] == "http-flow" for w in stats["workflows"]))

    def test_questions_may_come_with_the_events(self):
        status, out = self.call("POST", "/v1/triage", {"workflow": "inline", "questions": QUESTIONS, "items": [{"state": "service down"}]})
        self.assertEqual(200, status)
        self.assertEqual(0, out["results"][0]["id"])

    def test_feedback_is_checked_then_taught(self):
        self.call("PUT", "/v1/triage/workflows/fb", {"questions": QUESTIONS})
        status, out = self.call("POST", "/v1/triage/feedback", {"workflow": "fb", "items": [{"state": "invoice x", "answers": {"team": "billing", "urgent": False}}]})
        self.assertEqual((200, 1), (status, out["taught"]))
        self.assertEqual(400, self.call("POST", "/v1/triage/feedback", {"workflow": "fb", "items": [{"state": "x", "answers": {"team": "nope"}}]})[0])
        self.assertEqual(400, self.call("POST", "/v1/triage/feedback", {"workflow": "fb", "items": [{"state": "x", "answers": {"urgent": "yes"}}]})[0])
        self.assertEqual(404, self.call("POST", "/v1/triage/feedback", {"workflow": "none", "items": [{"state": "x", "answers": {"urgent": True}}]})[0])
        # the tagged event is now a cache hit, with the people's answer
        status, out = self.call("POST", "/v1/triage", {"workflow": "fb", "items": [{"state": "invoice x"}]})
        self.assertEqual(("cache", "billing", "auto"), (out["results"][0]["source"], out["results"][0]["answers"]["team"]["answer"], out["results"][0]["route"]))

    def test_refusals(self):
        self.assertEqual(404, self.call("POST", "/v1/triage", {"workflow": "nope", "items": [{"state": "x"}]})[0])
        self.assertEqual(400, self.call("POST", "/v1/triage", {"workflow": "Bad Name", "items": [{"state": "x"}]})[0])
        self.assertEqual(400, self.call("POST", "/v1/triage", {"workflow": "inline", "items": []})[0])
        self.assertEqual(400, self.call("POST", "/v1/triage", {"workflow": "inline", "items": [{"state": ""}]})[0])
        self.assertEqual(400, self.call("POST", "/v1/triage", {"workflow": "inline", "items": [{"state": "x", "extra": 1}]})[0])
        self.assertEqual(400, self.call("POST", "/v1/triage", {"workflow": "inline", "items": [{"state": "x"}] * (server.MAX_ITEMS + 1)})[0])
        self.assertEqual(400, self.call("PUT", "/v1/triage/workflows/bad", {"questions": QUESTIONS, "route_at": 7})[0])
        self.assertEqual(400, self.call("PUT", "/v1/triage/workflows/bad", {"questions": QUESTIONS, "unknown": 1})[0])


if __name__ == "__main__":
    unittest.main()
