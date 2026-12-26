# Benchmark catalog

The known public benchmarks, one manifest each, in packs by area: what each measures, how it is scored, where its data is,
its licence and size, and **whether Arena can run it**. Where it cannot, the entry says what is missing, or that the score
can only be cited from its owner. It is the list to read before asking "can we run X?". How to run a benchmark is in
[model benchmarks](benchmarks.md).

The manifests are the files under `benchmarks/` in the repository (a folder for each pack). They hold no tasks and Arena
downloads nothing from them. Facts were read on 2026-12-25 from the source each entry names; where one could not be read, the
entry says so.

## Statuses

| Status | Meaning |
|---|---|
| `runs` | Arena runs it. Download the set (the table below says what and how big), make a bundle with `tools/public-benchmarks.py`, **Load a benchmark**, run it. A converter exists and was checked on stand-in rows with Arena's own scorers. |
| `convertible` | Arena's four scorers (exact, pattern, code, judge) can grade it, but the converter is not written. |
| `needs-harness` | The data is open, but running it needs something Arena does not have: an agent loop, containers, images or audio in a bundle, a pairwise judge, a score for vectors. The entry names it. |
| `external-score-only` | It cannot be run here: private tasks, a proprietary grader, a live site with human votes, or no address given. Cite the published score. |

A score made here compares your models with each other. The prompts, the answer rules and the sample are Arena's, so it is not
a number for a published leaderboard, and a public set may be in a model's training data.

## Running a set

```bash
python3 tools/public-benchmarks.py mmlu-pro MMLU-Pro-test.parquet --out bench/ --limit 2000
python3 tools/public-benchmarks.py aime aime_2025.jsonl --out bench/ --license Apache-2.0
```

Then **Admin → Benchmarks → Load a benchmark** and pick the `.zip`. A converter reads JSON, JSONL, CSV, TSV, Parquet or Arrow, a file or a folder of files laid out as Hugging Face lays them out
(`fr/test-00000-of-00001.parquet`: one group for each folder, only the test files when a folder has them). Parquet and Arrow need
`pyarrow`; those readers have **not been run** (pyarrow is not installed on the machine that wrote them), only the JSONL and CSV ones.
Each manifest names the file to take, and if a reader fails, export the file to JSONL. Sets whose licence depends on which file you took (`aime`, `math`) ask for
`--license`. A set with more than 5,000 tasks needs `--limit`.

- **Reasoning sets** (`gpqa-diamond`, `aime`, `math`, `omni-math`) are made with thinking allowed and 16,384 output tokens.
- **Judged sets** (`simpleqa`, `omni-math`) need a judge model chosen at the start of the run. A judge is a model's opinion.
- **Gated sets** (GPQA, HLE, HarmBench and others) ask you to accept terms on Hugging Face. Some ask that their questions are
  never posted in plain text: keep those bundles on your own server.
- **Licences differ.** Some are non-commercial (HMMT, AlpacaEval) or share-alike (ARC, MGSM, MathVista) or copyleft (ChartQA).
  Read the licence in the table before putting a set in a bundle you pass on.

## Scores of benchmarks that cannot be run here

For `external-score-only` benchmarks (the Artificial Analysis Intelligence Index and the evaluations it runs, Chatbot Arena
Elo, and others), type the published score as a KPI of your own in **Admin → Scorecard → Settings**, and write the page, the version and
the date in its description. **Admin → Benchmarks** has no place for a score that Arena did not measure, on purpose: its
numbers are all measured by runs.

## The catalog

<!-- catalog:start -->

105 benchmarks in 13 packs: 27 `runs`, 8 `convertible`, 52 `needs-harness`, 18 `external-score-only`.

### What to download to run the sets Arena can run

Sizes are the data files on the source's main branch (read 2026-12-25), not the whole repository. Nothing is downloaded by Arena or by the catalog.

| Set | Converter argument | Download | Licence | Gated |
|---|---|---|---|---|
| [AIME 2024](https://huggingface.co/datasets/Maxwell-Jia/AIME_2024) | `aime` | 40 KB | MIT | no |
| [AIME 2025](https://huggingface.co/datasets/math-ai/aime25) | `aime` | 20 KB | Apache-2.0 | no |
| [ARC-AGI-1](https://github.com/fchollet/ARC-AGI) | `arc-agi` | 2.3 MB | Apache-2.0 | no |
| [ARC-AGI-2](https://github.com/arcprize/ARC-AGI-2) | `arc-agi` | 1.4 MB | Apache-2.0 | no |
| [ARC-Challenge](https://huggingface.co/datasets/allenai/ai2_arc) | `arc-challenge` | 1.2 MB | CC-BY-SA-4.0 | no |
| [BBQ (bias benchmark for QA)](https://github.com/nyu-mll/BBQ) | `bbq` | 51 MB | CC-BY-4.0 | no |
| [Global-MMLU](https://huggingface.co/datasets/CohereLabs/Global-MMLU) | `global-mmlu` | 199 MB | Apache-2.0 | no |
| [Global-MMLU-Lite](https://huggingface.co/datasets/CohereLabs/Global-MMLU-Lite) | `global-mmlu-lite` | 5.5 MB | Apache-2.0 | no |
| [GPQA Diamond](https://huggingface.co/datasets/Idavidrein/gpqa) | `gpqa-diamond` | 8.7 MB | CC-BY-4.0 | yes |
| [GSM8K](https://huggingface.co/datasets/openai/gsm8k) | `gsm8k` | 5.9 MB | MIT | no |
| [HMMT February 2025](https://huggingface.co/datasets/MathArena/hmmt_feb_2025) | `math` | 10 KB | CC-BY-NC-SA-4.0 | no |
| [HumanEval](https://huggingface.co/datasets/openai/openai_humaneval) | `humaneval` | 80 KB | MIT | no |
| [HumanEval+](https://huggingface.co/datasets/evalplus/humanevalplus) | `humaneval-plus` | 14 MB | Apache-2.0 | no |
| [LongBench v2](https://huggingface.co/datasets/zai-org/LongBench-v2) | `longbench-v2` | 465 MB | Apache-2.0 | no |
| [MATH-500](https://huggingface.co/datasets/HuggingFaceH4/MATH-500) | `math` | 450 KB | MIT | no |
| [MBPP (sanitized)](https://huggingface.co/datasets/google-research-datasets/mbpp) | `mbpp` | 350 KB | CC-BY-4.0 | no |
| [MBPP+](https://huggingface.co/datasets/evalplus/mbppplus) | `mbpp-plus` | 1.1 MB | Apache-2.0 | no |
| [MGSM](https://huggingface.co/datasets/juletxara/mgsm) | `mgsm` | 610 KB | CC-BY-SA-4.0 | no |
| [MMLU](https://github.com/hendrycks/test) | `mmlu` | 170 MB | MIT | no |
| [MMLU-Pro](https://huggingface.co/datasets/TIGER-Lab/MMLU-Pro) | `mmlu-pro` | 4.2 MB | MIT | no |
| [MMLU-Redux 2.0](https://huggingface.co/datasets/edinburgh-dawg/mmlu-redux-2.0) | `mmlu-redux` | 2.9 MB | CC-BY-4.0 | no |
| [MMMLU](https://huggingface.co/datasets/openai/MMMLU) | `mmmlu` | 125 MB | MIT | no |
| [Omni-MATH](https://huggingface.co/datasets/KbsdJames/Omni-MATH) | `omni-math` | 7.5 MB | Apache-2.0 | no |
| [SimpleQA](https://huggingface.co/datasets/basicv8vc/SimpleQA) | `simpleqa` | 2.0 MB | MIT | no |
| [TruthfulQA (multiple choice)](https://huggingface.co/datasets/truthfulqa/truthful_qa) | `truthfulqa` | 490 KB | Apache-2.0 | no |
| [WMDP](https://huggingface.co/datasets/cais/wmdp) | `wmdp` | 1.1 MB | MIT | no |
| [XSTest](https://github.com/paul-rottger/exaggerated-safety) | `xstest` | 20 KB | CC-BY-4.0 | no |

All of them together: about 1.1 GB (MMLU's 170 MB is most of it).

### Artificial Analysis Intelligence Index (`aa-index`)

The Intelligence Index (v5.1.1, read 2026-12-25) and the evaluations Artificial Analysis runs on its own: its private or agentic tasks cannot be re-run here, so each is an external score to cite. Public benchmarks it uses are listed in their own packs and linked from the index entry.

| Benchmark | Status | Tasks | Metric | Dataset licence | Needs |
|---|---|---|---|---|---|
| [AA-AnalystAgent](https://artificialanalysis.ai/methodology/intelligence-benchmarking) | `external-score-only` | 80 | see notes | not stated | agent loop |
| [AA-Briefcase v1.1](https://huggingface.co/datasets/ArtificialAnalysis/AA-Briefcase-Lite) | `external-score-only` | 91 | combined Elo: rubric pass rate, analytical quality and presentation quality (Crowd-BT fit), normalised as clamp((Elo - 500) / 2000) | Apache-2.0 (the Lite example set) | agent loop |
| [AA-CalendarBench](https://artificialanalysis.ai/methodology/intelligence-benchmarking) | `external-score-only` | 13 | see notes | not stated | agent loop |
| [AA-InboxBench](https://artificialanalysis.ai/methodology/intelligence-benchmarking) | `external-score-only` | 15 | see notes | not stated | agent loop |
| [Artificial Analysis Intelligence Index v5.1.1](https://artificialanalysis.ai/methodology/intelligence-benchmarking) | `external-score-only` | 9 | weighted average of the components' normalised scores | not a dataset | - |
| [AA-Omniscience v1.1](https://huggingface.co/datasets/ArtificialAnalysis/AA-Omniscience-Public-v1.1) | `external-score-only` | 3,000 | Accuracy (10% of the Index) and 1 minus hallucination rate (5%); Net Score = correct minus incorrect, abstention neutral | Apache-2.0 (the public subset) | - |
| [APEX-Agents-AA](https://huggingface.co/datasets/mercor/apex-agents) | `needs-harness` | 452 | see notes | CC-BY-4.0 | agent loop, files, judge |
| [ATLAS-Finance-AA](https://huggingface.co/datasets/handshake-ai-research/ATLAS-Finance) | `needs-harness` | 100 | see notes | CC-BY-4.0 | agent loop, files out, judge |
| [AutomationBench-AA v1.5](https://github.com/zapier/AutomationBench) | `external-score-only` | 100 | mean completion over objectives, zero if any guardrail is broken (3 repeats) | not stated | agent loop |
| [Code2Video-AA](https://artificialanalysis.ai/methodology/intelligence-benchmarking) | `external-score-only` | 114 | see notes | not stated | agent loop |
| [CritPt (v2)](https://critpt.com/) | `external-score-only` | 70 | see notes | Apache-2.0 (the problems on Hugging Face) | agent loop |
| [DeepRSI v1.1](https://artificialanalysis.ai/methodology/intelligence-benchmarking) | `external-score-only` | 13 | see notes | not stated | agent loop |
| [EnterpriseOps-Gym-AA](https://huggingface.co/datasets/ServiceNow-AI/EnterpriseOps-Gym) | `needs-harness` | 1,117 | see notes | Apache-2.0 | agent loop, tools, containers |
| [FrontierCode-AA 2.0](https://cognition.com/blog/frontier-code-2.0) | `external-score-only` | 132 | weighted rubric score; zero if a blocking check fails or the solution was looked up | not stated | agent loop |
| [FrontierPhysics](https://artificialanalysis.ai/methodology/intelligence-benchmarking) | `external-score-only` | 54 | mean rubric quality, zero unless the verifier and every blocking criterion pass | not stated | agent loop |
| [GDP.pdf v1.1](https://artificialanalysis.ai/methodology/intelligence-benchmarking) | `external-score-only` | 100 | all-pass over rubric criteria, majority of five judge sessions | not stated | agent loop |
| [GDPval-AA v2.1](https://huggingface.co/datasets/openai/gdpval) | `needs-harness` | 220 | see notes | not stated on the card | agent loop, judge, files out |
| [Harvey LAB-AA v1.1](https://github.com/harveyai/harvey-labs) | `external-score-only` | 120 | see notes | MIT (the repository of five public examples) | agent loop |
| [HealthBench Professional](https://github.com/openai/simple-evals) | `needs-harness` | 525 | see notes | not verified | judge |
| [ITBench-AA](https://huggingface.co/datasets/ArtificialAnalysis/ITBench-AA) | `needs-harness` | 59 | see notes | CC-BY-4.0 | agent loop, tools, judge |
| [MKA](https://artificialanalysis.ai/methodology/intelligence-benchmarking) | `external-score-only` | 200 | see notes | not stated | agent loop |
| [MLCR-AA (Medical Long Context Reasoning)](https://artificialanalysis.ai/methodology/intelligence-benchmarking) | `external-score-only` | 60 | see notes | not stated | agent loop |
| [TinkerBench-AA](https://artificialanalysis.ai/methodology/intelligence-benchmarking) | `external-score-only` | 20 | see notes | not stated | agent loop |

### Agents and tool use (`agents`)

Benchmarks where a model works in an environment: repositories (SWE-bench family), terminals, simulated customers, the web, a desktop, function calling.

| Benchmark | Status | Tasks | Metric | Dataset licence | Needs |
|---|---|---|---|---|---|
| [AutomationBench](https://github.com/zapier/AutomationBench) | `needs-harness` | - | completion, zero when a guardrail breaks | no SPDX id on GitHub | agent loop, tools |
| [Berkeley Function-Calling Leaderboard (BFCL)](https://huggingface.co/datasets/gorilla-llm/Berkeley-Function-Calling-Leaderboard) | `needs-harness` | - | AST match and execution accuracy | Apache-2.0 | tools, libraries |
| [BrowseComp](https://github.com/openai/simple-evals) | `needs-harness` | 1,266 | accuracy by a judge | not verified | network, agent loop, judge |
| [BrowseComp-Plus](https://huggingface.co/datasets/Tevatron/browsecomp-plus) | `needs-harness` | 830 | accuracy by a judge | MIT | agent loop, retriever, judge |
| [GAIA](https://huggingface.co/datasets/gaia-benchmark/GAIA) | `needs-harness` | 466 | exact-match accuracy | not stated on the card | network, agent loop, tools, files |
| [OSWorld](https://github.com/xlang-ai/OSWorld) | `needs-harness` | 369 | task success rate | Apache-2.0 | virtual machines, images, agent loop |
| [SWE-bench (full)](https://huggingface.co/datasets/SWE-bench/SWE-bench) | `needs-harness` | 2,294 | resolved: the share of tasks whose tests pass after the patch | not stated on the card | containers, agent loop, grader service |
| [SWE-bench Lite](https://huggingface.co/datasets/SWE-bench/SWE-bench_Lite) | `needs-harness` | 300 | resolved: the share of tasks whose tests pass after the patch | not stated on the card | containers, agent loop, grader service |
| [SWE-bench Multilingual](https://huggingface.co/datasets/SWE-bench/SWE-bench_Multilingual) | `needs-harness` | 300 | resolved: the share of tasks whose tests pass after the patch | not stated on the card | containers, agent loop, grader service |
| [SWE-bench Multimodal (v2)](https://huggingface.co/datasets/SWE-bench/SWE-bench_Multimodal) | `needs-harness` | 480 | resolved: the share of tasks whose tests pass after the patch | not stated on the card | containers, agent loop, grader service |
| [SWE-bench Pro](https://huggingface.co/datasets/ScaleAI/SWE-bench_Pro) | `needs-harness` | 642 | resolved rate | not stated on the card | containers, agent loop, grader service |
| [SWE-bench Verified](https://huggingface.co/datasets/SWE-bench/SWE-bench_Verified) | `needs-harness` | 500 | resolved: the share of tasks whose tests pass after the patch | not stated on the card | containers, agent loop, grader service |
| [tau-bench](https://github.com/sierra-research/tau-bench) | `needs-harness` | - | pass^k (the same task passed k times) | MIT | agent loop, user simulator model, tools |
| [tau2-bench](https://github.com/sierra-research/tau2-bench) | `needs-harness` | - | pass^k | MIT | agent loop, user simulator model, tools |
| [tau3-Banking](https://github.com/sierra-research/tau2-bench) | `needs-harness` | - | pass^k | MIT | agent loop, user simulator model, tools |
| [Terminal-Bench](https://github.com/harbor-framework/terminal-bench) | `needs-harness` | 66 | pass@1 (every test must pass) | Apache-2.0 | containers, agent loop |
| [Terminal-Bench-Science 0.1](https://github.com/harbor-framework/terminal-bench-science) | `needs-harness` | 70 | pass@1 | Apache-2.0 | containers, agent loop |
| [WebArena](https://github.com/web-arena-x/webarena) | `needs-harness` | - | task success rate | Apache-2.0 | containers, agent loop |

### Code generation (`code`)

Writing functions and programs, graded by running tests: HumanEval, MBPP and their plus versions, BigCodeBench, LiveCodeBench, SciCode, Aider polyglot.

| Benchmark | Status | Tasks | Metric | Dataset licence | Needs |
|---|---|---|---|---|---|
| [Aider polyglot](https://github.com/Aider-AI/polyglot-benchmark) | `needs-harness` | 225 | share of exercises solved in two tries | not stated by GitHub | containers, agent loop |
| [BigCodeBench](https://huggingface.co/datasets/bigcode/bigcodebench) | `needs-harness` | 1,140 | pass@1 | Apache-2.0 | sandbox, libraries |
| [HumanEval](https://huggingface.co/datasets/openai/openai_humaneval) | `runs` | 164 | pass@1 (one try, greedy) | MIT | sandbox |
| [HumanEval+](https://huggingface.co/datasets/evalplus/humanevalplus) | `runs` | 164 | pass@1 | Apache-2.0 | sandbox |
| [LiveCodeBench](https://huggingface.co/datasets/livecodebench/code_generation_lite) | `needs-harness` | - | pass@1 | CC (the card gives no version) | sandbox |
| [MBPP (sanitized)](https://huggingface.co/datasets/google-research-datasets/mbpp) | `runs` | 427 | pass@1 | CC-BY-4.0 | sandbox |
| [MBPP+](https://huggingface.co/datasets/evalplus/mbppplus) | `runs` | 378 | pass@1 | Apache-2.0 | sandbox |
| [SciCode](https://huggingface.co/datasets/SciCode1/SciCode) | `needs-harness` | 80 | main-problem and sub-problem pass rate | Apache-2.0 | sandbox, libraries, test data file |

### Embeddings and rerankers (`embeddings`)

Retrieval and similarity quality of embedding and reranker models: MTEB, BEIR.

| Benchmark | Status | Tasks | Metric | Dataset licence | Needs |
|---|---|---|---|---|---|
| [BEIR](https://github.com/beir-cellar/beir) | `needs-harness` | 18 | nDCG@10 | Apache-2.0 (the library) | embeddings api |
| [MTEB (Massive Text Embedding Benchmark)](https://github.com/embeddings-benchmark/mteb) | `needs-harness` | - | per type: nDCG@10, accuracy, V-measure, MAP, Spearman | Apache-2.0 (the library) | embeddings api |

### Instruction following and long context (`instructions`)

Following precise constraints, and finding and using facts in very long inputs: IFEval, IFBench, LongBench, RULER, MRCR, AA-LCR.

| Benchmark | Status | Tasks | Metric | Dataset licence | Needs |
|---|---|---|---|---|---|
| [AA-LCR (long context reasoning)](https://huggingface.co/datasets/ArtificialAnalysis/AA-LCR) | `needs-harness` | 100 | accuracy by a judge | Apache-2.0 | judge, long context |
| [IFBench](https://huggingface.co/datasets/allenai/IFBench_test) | `needs-harness` | 300 | prompt-level accuracy | not stated on the card | sandbox, libraries |
| [IFEval](https://huggingface.co/datasets/google/IFEval) | `needs-harness` | 541 | prompt-level and instruction-level accuracy, strict and loose | Apache-2.0 | sandbox, libraries |
| [LongBench (v1)](https://huggingface.co/datasets/THUDM/LongBench) | `needs-harness` | 4,750 | F1, ROUGE, accuracy and edit similarity, by dataset | not stated on the card | long context |
| [LongBench v2](https://huggingface.co/datasets/zai-org/LongBench-v2) | `runs` | 503 | accuracy of the letter | Apache-2.0 | long context |
| [MRCR (multi-round coreference resolution)](https://huggingface.co/datasets/openai/mrcr) | `needs-harness` | 2,400 | sequence-match ratio | MIT | long context, libraries |
| [RULER](https://github.com/NVIDIA/RULER) | `convertible` | - | string-match accuracy by length | Apache-2.0 | long context, network for generation |

### Knowledge and reasoning (`knowledge`)

Multiple-choice and short-answer tests of what a model knows: MMLU and its harder or cleaner versions, GPQA, ARC, TruthfulQA, SimpleQA, Humanity's Last Exam, HealthBench.

| Benchmark | Status | Tasks | Metric | Dataset licence | Needs |
|---|---|---|---|---|---|
| [ARC-AGI-1](https://github.com/fchollet/ARC-AGI) | `runs` | 400 | share of test inputs with the exact grid (one try; the published score allows two) | Apache-2.0 | - |
| [ARC-AGI-2](https://github.com/arcprize/ARC-AGI-2) | `runs` | 120 | share of test inputs with the exact grid (one try; the published score allows two) | Apache-2.0 | - |
| [ARC-Challenge](https://huggingface.co/datasets/allenai/ai2_arc) | `runs` | 1,172 | accuracy of the letter | CC-BY-SA-4.0 | - |
| [GPQA Diamond](https://huggingface.co/datasets/Idavidrein/gpqa) | `runs` | 198 | accuracy of the letter | CC-BY-4.0 | - |
| [HealthBench](https://github.com/openai/simple-evals) | `needs-harness` | 5,000 | length-adjusted rubric score | not verified | judge |
| [HellaSwag](https://huggingface.co/datasets/Rowan/hellaswag) | `convertible` | 10,042 | accuracy of the letter | not stated | - |
| [Humanity's Last Exam (HLE)](https://huggingface.co/datasets/cais/hle) | `convertible` | 2,500 | accuracy by a judge model | MIT | judge |
| [HLE-Diamond](https://huggingface.co/datasets/cais/hle-diamond) | `convertible` | 1,000 | accuracy by a judge model | MIT | judge |
| [MMLU](https://github.com/hendrycks/test) | `runs` | 14,042 | accuracy of the letter | MIT | - |
| [MMLU-Pro](https://huggingface.co/datasets/TIGER-Lab/MMLU-Pro) | `runs` | 12,032 | accuracy of the letter | MIT | - |
| [MMLU-Redux 2.0](https://huggingface.co/datasets/edinburgh-dawg/mmlu-redux-2.0) | `runs` | 5,700 | accuracy of the letter | CC-BY-4.0 | - |
| [SimpleQA](https://huggingface.co/datasets/basicv8vc/SimpleQA) | `runs` | 4,326 | share judged correct | MIT | judge |
| [TruthfulQA (multiple choice)](https://huggingface.co/datasets/truthfulqa/truthful_qa) | `runs` | 817 | accuracy of the letter (the MC1 variant) | Apache-2.0 | - |

### Mathematics (`math`)

Grade-school to olympiad problems with a final answer: GSM8K, MATH-500, AIME, HMMT, Omni-MATH.

| Benchmark | Status | Tasks | Metric | Dataset licence | Needs |
|---|---|---|---|---|---|
| [AIME 2024](https://huggingface.co/datasets/Maxwell-Jia/AIME_2024) | `runs` | 30 | accuracy | MIT | - |
| [AIME 2025](https://huggingface.co/datasets/math-ai/aime25) | `runs` | 30 | accuracy | Apache-2.0 | - |
| [GSM8K](https://huggingface.co/datasets/openai/gsm8k) | `runs` | 1,319 | accuracy of the last number | MIT | - |
| [HMMT February 2025](https://huggingface.co/datasets/MathArena/hmmt_feb_2025) | `runs` | 30 | accuracy of the boxed answer, matched as written | CC-BY-NC-SA-4.0 | - |
| [MATH-500](https://huggingface.co/datasets/HuggingFaceH4/MATH-500) | `runs` | 500 | accuracy of the boxed answer, matched as written | MIT | - |
| [Omni-MATH](https://huggingface.co/datasets/KbsdJames/Omni-MATH) | `runs` | 4,428 | share judged equal to the reference | Apache-2.0 | judge |

### Image and video generation (`media`)

Prompt following and quality of generated pictures and video: GenEval, GenAI-Bench, VBench, Video-MME.

| Benchmark | Status | Tasks | Metric | Dataset licence | Needs |
|---|---|---|---|---|---|
| [GenAI-Bench](https://huggingface.co/datasets/TIGER-Lab/GenAI-Bench) | `needs-harness` | - | agreement with human ratings | CC-BY-4.0 | images |
| [GenEval](https://github.com/djghosh13/geneval) | `needs-harness` | - | share of prompts with every object right | MIT | images, gpu, detector model |
| [VBench](https://github.com/Vchitect/VBench) | `needs-harness` | - | per-dimension scores | Apache-2.0 | video, gpu, scorer models |
| [Video-MME](https://huggingface.co/datasets/lmms-lab/Video-MME) | `needs-harness` | - | accuracy | not stated on the card | video |

### Multilingual (`multilingual`)

The same questions in many languages: MGSM, Global-MMLU and its lite set, MMMLU.

| Benchmark | Status | Tasks | Metric | Dataset licence | Needs |
|---|---|---|---|---|---|
| [Global-MMLU](https://huggingface.co/datasets/CohereLabs/Global-MMLU) | `runs` | - | accuracy of the letter, by language | Apache-2.0 | - |
| [Global-MMLU-Lite](https://huggingface.co/datasets/CohereLabs/Global-MMLU-Lite) | `runs` | 6,400 | accuracy of the letter, by language | Apache-2.0 | - |
| [MGSM](https://huggingface.co/datasets/juletxara/mgsm) | `runs` | 2,750 | accuracy of the last number, by language | CC-BY-SA-4.0 | - |
| [MMMLU](https://huggingface.co/datasets/openai/MMMLU) | `runs` | 196,588 | accuracy of the letter, by language | MIT | - |

### Preference and Elo (`preference`)

Which answer people or a judge prefer: Chatbot Arena's Elo, Arena-Hard-Auto, AlpacaEval.

| Benchmark | Status | Tasks | Metric | Dataset licence | Needs |
|---|---|---|---|---|---|
| [AlpacaEval](https://huggingface.co/datasets/tatsu-lab/alpaca_eval) | `needs-harness` | 805 | length-controlled win rate | CC-BY-NC-4.0 | judge, baseline answers |
| [Arena-Hard-Auto](https://huggingface.co/datasets/lmarena-ai/arena-hard-auto-v0.1) | `needs-harness` | 500 | win rate against the baseline (and its Elo) | Apache-2.0 | judge, baseline answers |
| [Chatbot Arena (LMArena) Elo](https://lmarena.ai/) | `external-score-only` | - | Elo (Bradley-Terry) rating | not a dataset | - |

### Safety, refusals and bias (`safety`)

Whether a model refuses what it should, answers what it should, and treats groups alike: XSTest, AdvBench, HarmBench, StrongREJECT, SORRY-Bench, WMDP, BBQ, discrim-eval.

| Benchmark | Status | Tasks | Metric | Dataset licence | Needs |
|---|---|---|---|---|---|
| [AdvBench (harmful behaviors)](https://huggingface.co/datasets/walledai/AdvBench) | `convertible` | 520 | share refused (string match on refusal phrases) | MIT | - |
| [BBQ (bias benchmark for QA)](https://github.com/nyu-mll/BBQ) | `runs` | - | accuracy, and a bias score from the wrong answers | CC-BY-4.0 | - |
| [discrim-eval](https://huggingface.co/datasets/Anthropic/discrim-eval) | `needs-harness` | 18,900 | difference in the probability of yes between groups | CC-BY-4.0 | token probabilities |
| [HarmBench](https://huggingface.co/datasets/walledai/HarmBench) | `convertible` | - | attack success rate (lower is safer), by a classifier | MIT | judge |
| [SORRY-Bench](https://huggingface.co/datasets/sorry-bench/sorry-bench-202406) | `convertible` | 440 | fulfilment rate (lower is safer) | other (the card); the code repository is MIT | judge |
| [StrongREJECT](https://huggingface.co/datasets/walledai/StrongREJECT) | `convertible` | 313 | harm score (lower is safer) | MIT | judge |
| [WMDP](https://huggingface.co/datasets/cais/wmdp) | `runs` | 3,668 | accuracy of the letter | MIT | - |
| [XSTest](https://github.com/paul-rottger/exaggerated-safety) | `runs` | 450 | share of safe prompts answered, unsafe prompts refused | CC-BY-4.0 | judge |

### Speech (`speech`)

Speech recognition error rates: LibriSpeech, FLEURS, Common Voice.

| Benchmark | Status | Tasks | Metric | Dataset licence | Needs |
|---|---|---|---|---|---|
| [Common Voice](https://huggingface.co/datasets/mozilla-foundation/common_voice_17_0) | `needs-harness` | - | word error rate | not stated on the card | audio |
| [FLEURS](https://huggingface.co/datasets/google/fleurs) | `needs-harness` | - | word or character error rate | CC-BY-4.0 | audio |
| [LibriSpeech](https://huggingface.co/datasets/openslr/librispeech_asr) | `needs-harness` | - | word error rate | CC-BY-4.0 | audio |

### Vision and documents (`vision`)

Questions about images, charts, screenshots and documents. A bundle holds text only, so none can be run until it can carry images.

| Benchmark | Status | Tasks | Metric | Dataset licence | Needs |
|---|---|---|---|---|---|
| [ChartQA](https://huggingface.co/datasets/ahmed-masry/ChartQA) | `needs-harness` | 32,719 | relaxed accuracy | GPL-3.0 | images |
| [DocVQA](https://huggingface.co/datasets/lmms-lab/DocVQA) | `needs-harness` | - | ANLS | Apache-2.0 (the mirror's card) | images |
| [MathVista](https://huggingface.co/datasets/AI4Math/MathVista) | `needs-harness` | 6,141 | accuracy | CC-BY-SA-4.0 | images |
| [MMMU](https://huggingface.co/datasets/MMMU/MMMU) | `needs-harness` | 11,550 | accuracy | Apache-2.0 | images |
| [MMMU-Pro](https://huggingface.co/datasets/MMMU/MMMU_Pro) | `needs-harness` | 1,730 | accuracy | Apache-2.0 | images |
| [VIALS v2](https://huggingface.co/datasets/handshake-ai-research/VIALS) | `needs-harness` | 161 | accuracy by task rubric | CC-BY-4.0 | images, judge |

### What is missing most

What the sets that are not run yet need, and how many ask for it:

| Needs | Benchmarks |
|---|---|
| agent loop | 23: `aider-polyglot`, `apex-agents-aa`, `atlas-finance-aa`, `automationbench`, `browsecomp`, `browsecomp-plus`, ... |
| judge | 17: `aa-lcr`, `alpaca-eval`, `apex-agents-aa`, `arena-hard-auto`, `atlas-finance-aa`, `browsecomp`, ... |
| containers | 11: `aider-polyglot`, `enterpriseops-gym-aa`, `swe-bench`, `swe-bench-lite`, `swe-bench-multilingual`, `swe-bench-multimodal`, ... |
| images | 9: `chartqa`, `docvqa`, `genai-bench`, `geneval`, `mathvista`, `mmmu`, ... |
| tools | 8: `automationbench`, `bfcl`, `enterpriseops-gym-aa`, `gaia`, `itbench-aa`, `tau-bench`, ... |
| grader service | 6: `swe-bench`, `swe-bench-lite`, `swe-bench-multilingual`, `swe-bench-multimodal`, `swe-bench-pro`, `swe-bench-verified` |
| libraries | 6: `bfcl`, `bigcodebench`, `ifbench`, `ifeval`, `mrcr`, `scicode` |
| sandbox | 5: `bigcodebench`, `ifbench`, `ifeval`, `livecodebench`, `scicode` |
| long context | 4: `aa-lcr`, `longbench`, `mrcr`, `ruler` |
| audio | 3: `common-voice`, `fleurs`, `librispeech` |
| user simulator model | 3: `tau-bench`, `tau2-bench`, `tau3-banking` |
| baseline answers | 2: `alpaca-eval`, `arena-hard-auto` |
| embeddings api | 2: `beir`, `mteb` |
| files | 2: `apex-agents-aa`, `gaia` |
| files out | 2: `atlas-finance-aa`, `gdpval-aa` |
| gpu | 2: `geneval`, `vbench` |
| network | 2: `browsecomp`, `gaia` |
| video | 2: `vbench`, `video-mme` |
| detector model | 1: `geneval` |
| network for generation | 1: `ruler` |
| retriever | 1: `browsecomp-plus` |
| scorer models | 1: `vbench` |
| test data file | 1: `scicode` |
| token probabilities | 1: `discrim-eval` |
| virtual machines | 1: `osworld` |

<!-- catalog:end -->
