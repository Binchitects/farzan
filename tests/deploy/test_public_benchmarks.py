# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
"""tools/public-benchmarks.py: each set, made from stand-in rows in the datasets' own shapes (tests/fixtures/public-benchmarks;
none of the datasets' tasks), is a bundle of the kind Arena loads, the same as the committed one, and the scorer of every task
accepts the answer of a stand-in model that knows the answer and refuses one that does not.

The committed bundles are also read, and scored with Arena's own scorers, by PublicBenchmarkTests (C#). To renew them after a
change to the tool:  python3 tests/deploy/test_public_benchmarks.py --renew
"""
import importlib.util
import json
import pathlib
import re
import sys
import tempfile
import unittest
import zipfile

ROOT = pathlib.Path(__file__).resolve().parents[2]
FIX = ROOT / "tests" / "fixtures" / "public-benchmarks"
BUNDLES = FIX / "bundles"
spec = importlib.util.spec_from_file_location("pb", ROOT / "tools" / "public-benchmarks.py")
pb = importlib.util.module_from_spec(spec)
spec.loader.exec_module(pb)

# set -> (stand-in input, extra build arguments)
CASES = {
    "humaneval": ("humaneval.jsonl", {}), "mbpp": ("mbpp.json", {}), "gsm8k": ("gsm8k.jsonl", {}),
    "mmlu": ("mmlu", {}),
    "mmlu-pro": ("mmlu-pro", {}), "mmlu-redux": ("mmlu-redux", {}), "gpqa-diamond": ("gpqa_diamond.csv", {}),
    "aime": ("aime25", {"licence": "Apache-2.0"}), "math": ("math500", {"licence": "MIT"}), "arc-challenge": ("arc", {}),
    "truthfulqa": ("truthfulqa", {}), "mgsm": ("mgsm", {}), "global-mmlu-lite": ("global-mmlu-lite", {}),
    "simpleqa": ("simple_qa_test_set.csv", {}), "omni-math": ("omni-math-set", {}),
    "humaneval-plus": ("humaneval-plus.jsonl", {}), "mbpp-plus": ("mbpp-plus.json", {}), "global-mmlu": ("global-mmlu-lite", {}),
    "mmmlu": ("mmmlu", {}), "wmdp": ("wmdp-set", {}), "bbq": ("bbq-set", {}),
    "arc-agi": ("arc-agi-set", {}), "xstest": ("xstest-set", {}), "longbench-v2": ("longbench-set", {}),
    "hmmt-nov-2025": ("hmmt-nov-2025-set", {}),
    "brumo-2025": ("brumo-2025-set", {}),
    "aime-2026": ("aime-2026-set", {}),
    "hmmt-feb-2026": ("hmmt-feb-2026-set", {}),
    "cmimc-2025": ("cmimc-2025-set", {}),
    "matharena-apex-shortlist": ("matharena-apex-shortlist-set", {}),
    "amo-bench": ("amo-bench-set", {}),
    "imo-proofbench": ("imo-proofbench-set", {}),
    "imo-answerbench": ("imo-answerbench-set", {}),
    "beyond-aime": ("beyond-aime-set", {}),
    "math-perturb": ("math-perturb-set", {}),
    "olymmath": ("olymmath-set", {}),
    "polymath": ("polymath-set", {"licence": "not stated"}),
    "cruxeval": ("cruxeval-set", {}),
    "bbh": ("bbh-set", {"licence": "MIT"}),
    "financebench": ("financebench-set", {}),
    "finqa": ("finqa-set", {}),
    "jailbreakbench": ("jailbreakbench-set", {}),
    "cmmlu": ("cmmlu-set", {}),
    "ceval": ("ceval-set", {}),
    "jmmlu": ("jmmlu-set", {}),
    "kmmlu": ("kmmlu-set", {}),
    "afrimmlu": ("afrimmlu-set", {}),
    "medxpertqa-text": ("medxpertqa-text-set", {}),
    "or-bench": ("or-bench-set", {}),
    "include": ("include-set", {}),
    "include-base-44": ("include-base-44-set", {}),
    "do-not-answer": ("do-not-answer-set", {}),
    "musr": ("musr-set", {}),
    "cti-bench": ("cti-bench-set", {}),
    "drop": ("drop-set", {}),
    "mmlu-cf": ("mmlu-cf-set", {}),
    "medqa-usmle": ("medqa-usmle-set", {}),
    "facts-grounding": ("facts-grounding-set", {}),
    "seaexam": ("seaexam-set", {}),
    "halueval": ("halueval-set", {}),
    "medmcqa": ("medmcqa-set", {}),
    "pubmedqa": ("pubmedqa-set", {}),
    "mmlu-prox": ("mmlu-prox-set", {}),
    "belebele": ("belebele-set", {}),
    "global-piqa": ("global-piqa-set", {}),
    "xnli": ("xnli-set", {}),
    "followbench": ("followbench-set", {}),
    "multi-if": ("multi-if-set", {}),
    "supergpqa": ("supergpqa-set", {}),
    "bbeh": ("bbeh-set", {}),
}
WRONG = "No idea."


def read(zip_path):
    with zipfile.ZipFile(zip_path) as z:
        manifest = json.loads(z.read("benchmark.yaml"))
        tasks = [json.loads(x) for x in z.read("tasks.jsonl").decode().splitlines()]
    return manifest, tasks


def make(kind, out):
    src, extra = CASES[kind]
    ref = pathlib.Path(out) / f"{kind}.reference.json"
    target, _ = pb.build(kind, FIX / src, out, per_subject=10, reference=ref, **extra)
    return target, ref


class PublicBenchmarks(unittest.TestCase):
    def test_every_set_is_a_bundle_equal_to_the_committed_one(self):
        for kind in CASES:
            with self.subTest(kind), tempfile.TemporaryDirectory() as d:
                target, ref = make(kind, d)
                committed = BUNDLES / target.name
                self.assertTrue(committed.exists(), f"{committed.name} is not committed: run this file with --renew")
                self.assertEqual(read(target), read(committed))
                m, tasks = read(target)
                self.assertTrue(m["license"])
                self.assertEqual(len({t["id"] for t in tasks}), len(tasks))
                self.assertLessEqual(len(tasks), 5000)
                refs = json.loads(ref.read_text())
                self.assertEqual(refs, json.loads((BUNDLES / f"{kind}.reference.json").read_text()), kind)

    def test_a_standin_model_that_knows_the_answers_passes_and_one_that_does_not_fails(self):
        for kind in CASES:
            with self.subTest(kind), tempfile.TemporaryDirectory() as d:
                target, ref = make(kind, d)
                _, tasks = read(target)
                refs = json.loads(ref.read_text())
                graded = 0
                for t in tasks:
                    s = t["scorer"]
                    if s["type"] not in ("regex", "exact") or t["id"] not in refs:
                        continue  # code and judged tasks are run by Arena, not here
                    graded += 1
                    self.assertTrue(grade(s, refs[t["id"]]), f"{t['id']}: the right answer fails")
                    self.assertFalse(grade(s, WRONG), f"{t['id']}: a wrong answer passes")
                self.assertTrue(graded or all(t["scorer"]["type"] in ("code", "judge") for t in tasks), kind)  # code and judged tasks are run by Arena, not here

    def test_judged_sets_say_what_the_judge_compares_with(self):
        for kind in ("simpleqa", "omni-math"):
            with tempfile.TemporaryDirectory() as d:
                _, tasks = read(make(kind, d)[0])
                self.assertTrue(all(t["scorer"]["type"] == "judge" and "reference" in t["scorer"]["rubric"] for t in tasks))

    def test_a_set_whose_licence_depends_on_the_file_asks_for_it(self):
        with tempfile.TemporaryDirectory() as d, self.assertRaises(SystemExit):
            pb.build("aime", FIX / "aime25", d)

    def test_a_folder_laid_out_as_hugging_face_lays_it_out_gives_the_test_split_with_a_group_for_each_folder(self):
        for kind, groups, left_out in (
            ("mgsm", {"fr", "de"}, "d'entra\u00eenement"), ("global-mmlu-lite", {"fr", "de"}, "d\u00e9veloppement"), ("arc-challenge", None, "easy stand-in"),
            ("mmlu-pro", {"astronomy", "math"}, "validation stand-in"),
        ):
            with self.subTest(kind), tempfile.TemporaryDirectory() as d:
                _, tasks = read(make(kind, d)[0])
                if groups:
                    self.assertEqual({t["category"] for t in tasks}, groups, kind)
                self.assertEqual(len({t["id"] for t in tasks}), len(tasks), kind)
                self.assertFalse([t for t in tasks if left_out in t["prompt"]], kind)

    def test_a_csv_with_a_header_row_is_read_as_the_real_simpleqa_file_is(self):
        with tempfile.TemporaryDirectory() as d:
            _, tasks = read(make("simpleqa", d)[0])
            self.assertIn("1850", tasks[0]["scorer"]["rubric"])

    def test_gpqa_options_are_shuffled_the_same_way_every_time(self):
        with tempfile.TemporaryDirectory() as a, tempfile.TemporaryDirectory() as b:
            self.assertEqual(read(make("gpqa-diamond", a)[0]), read(make("gpqa-diamond", b)[0]))

    def test_mmlu_redux_leaves_out_the_questions_its_annotators_rejected(self):
        with tempfile.TemporaryDirectory() as d:
            self.assertEqual(len(read(make("mmlu-redux", d)[0])[1]), 1)

    def test_a_boxed_answer_must_be_the_last_box_and_as_written(self):
        s = pb.boxed_scorer("\\frac{3}{4}")
        self.assertTrue(grade(s, "so \\boxed{ \\frac{3}{4} }"))
        self.assertTrue(grade(s, "\\boxed{1} no, \\boxed{\\frac{3}{4}}"))
        self.assertFalse(grade(s, "\\boxed{\\frac{3}{4}} no, \\boxed{1}"))
        self.assertFalse(grade(s, "\\boxed{0.75}"))


def grade(scorer, answer):
    """The scorers as Arena's BenchmarkScorers defines them, for exact (number) and regex; the C# tests run the real ones."""
    if scorer["type"] == "exact":
        nums = re.findall(r"-?\d[\d,]*\.?\d*", answer)
        return bool(nums) and any(float(nums[-1].replace(",", "")) == float(e) for e in scorer["expected"])
    return re.search(scorer["pattern"].replace("\\z", "\\Z"), answer, re.I) is not None


if __name__ == "__main__":
    if "--renew" in sys.argv:
        BUNDLES.mkdir(parents=True, exist_ok=True)
        for k in CASES:
            with tempfile.TemporaryDirectory() as d:
                target, ref = make(k, d)
                (BUNDLES / target.name).write_bytes(target.read_bytes())
                (BUNDLES / f"{k}.reference.json").write_text(ref.read_text())
        print("renewed")
    else:
        unittest.main()
