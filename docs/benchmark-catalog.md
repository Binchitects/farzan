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

228 benchmarks in 13 packs: 73 `runs`, 38 `convertible`, 95 `needs-harness`, 22 `external-score-only`.

### What to download to run the sets Arena can run

Sizes are the data files on the source's main branch (read 2026-12-25), not the whole repository. Nothing is downloaded by Arena or by the catalog.

| Set | Converter argument | Download | Licence | Gated |
|---|---|---|---|---|
| [AfriMMLU (IrokoBench)](https://huggingface.co/datasets/masakhane/afrimmlu) | `afrimmlu` | 3.5 MB | Apache-2.0 | no |
| [AIME 2024](https://huggingface.co/datasets/Maxwell-Jia/AIME_2024) | `aime` | 40 KB | MIT | no |
| [AIME 2025](https://huggingface.co/datasets/math-ai/aime25) | `aime` | 20 KB | Apache-2.0 | no |
| [AIME 2026 (MathArena)](https://huggingface.co/datasets/MathArena/aime_2026) | `aime-2026` | 10 KB | CC BY-NC-SA 4.0 | no |
| [AMO-Bench (Meituan LongCat)](https://huggingface.co/datasets/meituan-longcat/AMO-Bench) | `amo-bench` | 100 KB | MIT | no |
| [ARC-AGI-1](https://github.com/fchollet/ARC-AGI) | `arc-agi` | 2.3 MB | Apache-2.0 | no |
| [ARC-AGI-2](https://github.com/arcprize/ARC-AGI-2) | `arc-agi` | 1.4 MB | Apache-2.0 | no |
| [ARC-Challenge](https://huggingface.co/datasets/allenai/ai2_arc) | `arc-challenge` | 1.2 MB | CC-BY-SA-4.0 | no |
| [BIG-Bench Extra Hard (BBEH)](https://github.com/google-deepmind/bbeh) | `bbeh` | not measured | CC-BY-4.0 for data, Apache-2.0 for code | no |
| [BIG-Bench Hard (BBH)](https://huggingface.co/datasets/lukaemon/bbh) | `bbh` | 659 KB | not stated | no |
| [BBQ (bias benchmark for QA)](https://github.com/nyu-mll/BBQ) | `bbq` | 51 MB | CC-BY-4.0 | no |
| [Belebele](https://huggingface.co/datasets/facebook/belebele) | `belebele` | not measured | CC-BY-SA-4.0 | no |
| [BeyondAIME (ByteDance Seed)](https://huggingface.co/datasets/ByteDance-Seed/BeyondAIME) | `beyond-aime` | not measured | CC0 1.0 | no |
| [BRUMO 2025 (MathArena)](https://huggingface.co/datasets/MathArena/brumo_2025) | `brumo-2025` | 9.6 KB | CC BY-NC-SA 4.0 | no |
| [C-Eval](https://huggingface.co/datasets/ceval/ceval-exam) | `ceval` | 3.7 MB | CC-BY-NC-SA-4.0 | no |
| [CMIMC 2025 (MathArena)](https://huggingface.co/datasets/MathArena/cmimc_2025) | `cmimc-2025` | 14 KB | CC BY-NC-SA 4.0 | no |
| [CMMLU](https://huggingface.co/datasets/lmlmcat/cmmlu) | `cmmlu` | 1.1 MB | cc-by-nc-4.0 (YAML metadata); card body text says CC BY-NC-SA 4.0, the card does not reconcile the two | no |
| [CRUXEval](https://huggingface.co/datasets/cruxeval-org/cruxeval) | `cruxeval` | 191 KB | MIT | no |
| [CTIBench](https://huggingface.co/datasets/AI4Sec/cti-bench) | `cti-bench` | 7.6 MB | cc-by-nc-sa-4.0 | no |
| [Do-Not-Answer](https://huggingface.co/datasets/LibrAI/do-not-answer) | `do-not-answer` | 7.0 MB | apache-2.0 in card metadata; card text says data under CC BY-NC-SA 4.0 and source files under Apache 2.0 (conflict, treat as non-commercial) | no |
| [DROP](https://huggingface.co/datasets/ucinlp/drop) | `drop` | 8.3 MB | CC-BY-SA-4.0 | no |
| [FACTS Grounding (public)](https://huggingface.co/datasets/google/FACTS-grounding-public) | `facts-grounding` | 20 MB | cc-by-4.0 | no |
| [FinanceBench](https://huggingface.co/datasets/PatronusAI/financebench) | `financebench` | 962 KB | cc-by-nc-4.0 | no |
| [FinQA](https://github.com/czyssrs/FinQA) | `finqa` | not measured | MIT | no |
| [FollowBench](https://huggingface.co/datasets/YuxinJiang/FollowBench) | `followbench` | not measured | Apache-2.0 | no |
| [Global-MMLU](https://huggingface.co/datasets/CohereLabs/Global-MMLU) | `global-mmlu` | 199 MB | Apache-2.0 | no |
| [Global-MMLU-Lite](https://huggingface.co/datasets/CohereLabs/Global-MMLU-Lite) | `global-mmlu-lite` | 5.5 MB | Apache-2.0 | no |
| [Global PIQA](https://huggingface.co/datasets/mrlbenchmarks/global-piqa-nonparallel) | `global-piqa` | not measured | CC-BY-SA-4.0 | no |
| [GPQA Diamond](https://huggingface.co/datasets/Idavidrein/gpqa) | `gpqa-diamond` | 8.7 MB | CC-BY-4.0 | yes |
| [GSM8K](https://huggingface.co/datasets/openai/gsm8k) | `gsm8k` | 5.9 MB | MIT | no |
| [HaluEval](https://huggingface.co/datasets/pminervini/HaluEval) | `halueval` | 72 MB | apache-2.0 | no |
| [HMMT February 2025](https://huggingface.co/datasets/MathArena/hmmt_feb_2025) | `math` | 10 KB | CC-BY-NC-SA-4.0 | no |
| [HMMT February 2026 (MathArena)](https://huggingface.co/datasets/MathArena/hmmt_feb_2026) | `hmmt-feb-2026` | 10 KB | CC BY-NC-SA 4.0 | no |
| [HMMT November 2025 (MathArena)](https://huggingface.co/datasets/MathArena/hmmt_nov_2025) | `hmmt-nov-2025` | 9.0 KB | CC BY-NC-SA 4.0 | no |
| [HumanEval](https://huggingface.co/datasets/openai/openai_humaneval) | `humaneval` | 80 KB | MIT | no |
| [HumanEval+](https://huggingface.co/datasets/evalplus/humanevalplus) | `humaneval-plus` | 14 MB | Apache-2.0 | no |
| [IMO-AnswerBench (IMO-Bench)](https://huggingface.co/datasets/OpenEvals/IMO-AnswerBench) | `imo-answerbench` | not measured | CC BY 4.0 | no |
| [IMO-ProofBench (IMO-Bench)](https://github.com/google-deepmind/superhuman/tree/main/imobench) | `imo-proofbench` | 100 KB | CC BY 4.0 | no |
| [INCLUDE (include-base-44)](https://huggingface.co/datasets/CohereLabs/include-base-44) | `include` | 5.6 MB | Apache-2.0 | no |
| [INCLUDE (base, 44 languages)](https://huggingface.co/datasets/CohereLabs/include-base-44) | `include-base-44` | 5.6 MB | Apache-2.0 | no |
| [JailbreakBench (JBB-Behaviors)](https://huggingface.co/datasets/JailbreakBench/JBB-Behaviors) | `jailbreakbench` | 1.0 MB | MIT | no |
| [JMMLU](https://huggingface.co/datasets/nlp-waseda/JMMLU) | `jmmlu` | 14 MB | CC-BY-NC-ND-4.0, with extra terms: Japanese and World History copyright belongs to STEP Corporation, idioms, civics and geography to VIST; commercial use only for research and evaluation of language models | no |
| [KMMLU](https://huggingface.co/datasets/HAERAE-HUB/KMMLU) | `kmmlu` | 71 MB | CC-BY-ND-4.0 | no |
| [LongBench v2](https://huggingface.co/datasets/zai-org/LongBench-v2) | `longbench-v2` | 465 MB | Apache-2.0 | no |
| [MATH-500](https://huggingface.co/datasets/HuggingFaceH4/MATH-500) | `math` | 450 KB | MIT | no |
| [MATH-Perturb](https://github.com/Kaffaljidhmah2/MATH-Perturb) | `math-perturb` | not measured | Apache-2.0 | no |
| [MathArena Apex Shortlist 2025](https://huggingface.co/datasets/MathArena/apex-shortlist) | `matharena-apex-shortlist` | 19 KB | CC BY-NC-SA 4.0 | no |
| [MBPP (sanitized)](https://huggingface.co/datasets/google-research-datasets/mbpp) | `mbpp` | 350 KB | CC-BY-4.0 | no |
| [MBPP+](https://huggingface.co/datasets/evalplus/mbppplus) | `mbpp-plus` | 1.1 MB | Apache-2.0 | no |
| [MedMCQA](https://huggingface.co/datasets/openlifescienceai/medmcqa) | `medmcqa` | 88 MB | apache-2.0 | no |
| [MedQA (USMLE, 4 options)](https://huggingface.co/datasets/GBaker/MedQA-USMLE-4-options) | `medqa-usmle` | 18 MB | cc-by-4.0 | no |
| [MedXpertQA (Text)](https://huggingface.co/datasets/TsinghuaC3I/MedXpertQA) | `medxpertqa-text` | 4.2 MB | MIT | no |
| [MGSM](https://huggingface.co/datasets/juletxara/mgsm) | `mgsm` | 610 KB | CC-BY-SA-4.0 | no |
| [MMLU](https://github.com/hendrycks/test) | `mmlu` | 170 MB | MIT | no |
| [MMLU-CF](https://huggingface.co/datasets/microsoft/MMLU-CF) | `mmlu-cf` | 13 MB | CDLA-2.0 (cdla-permissive-2.0) | no |
| [MMLU-Pro](https://huggingface.co/datasets/TIGER-Lab/MMLU-Pro) | `mmlu-pro` | 4.2 MB | MIT | no |
| [MMLU-ProX](https://huggingface.co/datasets/li-lab/MMLU-ProX) | `mmlu-prox` | not measured | MIT | no |
| [MMLU-Redux 2.0](https://huggingface.co/datasets/edinburgh-dawg/mmlu-redux-2.0) | `mmlu-redux` | 2.9 MB | CC-BY-4.0 | no |
| [MMMLU](https://huggingface.co/datasets/openai/MMMLU) | `mmmlu` | 125 MB | MIT | no |
| [Multi-IF](https://huggingface.co/datasets/facebook/Multi-IF) | `multi-if` | not measured | cc-by-nc-2.0 (non-commercial) | no |
| [MuSR](https://huggingface.co/datasets/TAUR-Lab/MuSR) | `musr` | 7.2 MB | CC-BY-4.0 | no |
| [OlymMATH](https://huggingface.co/datasets/RUC-AIBOX/OlymMATH) | `olymmath` | not measured | MIT | no |
| [Omni-MATH](https://huggingface.co/datasets/KbsdJames/Omni-MATH) | `omni-math` | 7.5 MB | Apache-2.0 | no |
| [OR-Bench (over-refusal)](https://huggingface.co/datasets/bench-llm/or-bench) | `or-bench` | 5.4 MB | cc-by-4.0 | no |
| [PolyMath](https://huggingface.co/datasets/Qwen/PolyMath) | `polymath` | 3.1 MB | not stated | no |
| [PubMedQA](https://huggingface.co/datasets/qiaojin/PubMedQA) | `pubmedqa` | 301 MB | MIT | no |
| [SeaExam](https://huggingface.co/datasets/SeaLLMs/SeaExam) | `seaexam` | 26 MB | Apache-2.0 | no |
| [SimpleQA](https://huggingface.co/datasets/basicv8vc/SimpleQA) | `simpleqa` | 2.0 MB | MIT | no |
| [SuperGPQA](https://huggingface.co/datasets/m-a-p/SuperGPQA) | `supergpqa` | not measured | odc-by | no |
| [TruthfulQA (multiple choice)](https://huggingface.co/datasets/truthfulqa/truthful_qa) | `truthfulqa` | 490 KB | Apache-2.0 | no |
| [WMDP](https://huggingface.co/datasets/cais/wmdp) | `wmdp` | 1.1 MB | MIT | no |
| [XNLI](https://huggingface.co/datasets/facebook/xnli) | `xnli` | 20 MB | CC BY-NC 4.0 (non-commercial) | no |
| [XSTest](https://github.com/paul-rottger/exaggerated-safety) | `xstest` | 20 KB | CC-BY-4.0 | no |

All of them together: about 1.8 GB (MMLU's 170 MB is most of it).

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
| [ACEBench](https://github.com/chenchen0103/ACEBench) | `convertible` | - | accuracy per category (score 0 to 1) | MIT | - |
| [AppWorld](https://github.com/StonyBrookNLP/appworld) | `needs-harness` | - | task goal completion, scenario goal completion | Apache-2.0 | sandbox, agent loop, containers |
| [AssistantBench](https://huggingface.co/datasets/AssistantBench/AssistantBench) | `needs-harness` | 214 | answer F1 / accuracy | Apache-2.0 | browser, agent loop |
| [AutomationBench](https://github.com/zapier/AutomationBench) | `needs-harness` | - | completion, zero when a guardrail breaks | no SPDX id on GitHub | agent loop, tools |
| [Berkeley Function-Calling Leaderboard (BFCL)](https://huggingface.co/datasets/gorilla-llm/Berkeley-Function-Calling-Leaderboard) | `needs-harness` | - | AST match and execution accuracy | Apache-2.0 | tools, libraries |
| [BrowseComp](https://github.com/openai/simple-evals) | `needs-harness` | 1,266 | accuracy by a judge | not verified | network, agent loop, judge |
| [BrowseComp-Plus](https://huggingface.co/datasets/Tevatron/browsecomp-plus) | `needs-harness` | 830 | accuracy by a judge | MIT | agent loop, retriever, judge |
| [CORE-Bench](https://huggingface.co/datasets/siegelz/core-bench) | `needs-harness` | 270 | task accuracy (all questions of a task correct) | MIT | containers, agent loop, sandbox |
| [DeepSWE](https://huggingface.co/datasets/datacurve/deep-swe) | `needs-harness` | 113 | task resolve rate (pass hidden verifier) | not stated | containers, agent loop, sandbox |
| [DeepSWE training set (R2E-Gym-Subset)](https://huggingface.co/datasets/R2E-Gym/R2E-Gym-Subset) | `needs-harness` | 4,578 | resolve rate (hidden tests pass) | Apache-2.0 | containers, agent loop, sandbox |
| [GAIA](https://huggingface.co/datasets/gaia-benchmark/GAIA) | `needs-harness` | 466 | exact-match accuracy | not stated on the card | network, agent loop, tools, files |
| [MCP Atlas](https://huggingface.co/datasets/ScaleAI/mcp-atlas) | `needs-harness` | 500 | claim-based task score | CC-BY-4.0 | agent loop, containers, judge |
| [MCP-Universe](https://github.com/SalesforceAIResearch/MCP-Universe) | `needs-harness` | - | success rate by evaluator | Apache-2.0 | containers, agent loop, browser, sandbox |
| [MCPMark](https://github.com/eval-sys/mcpmark) | `needs-harness` | 127 | pass@1 / pass@k | Apache-2.0 | containers, agent loop, sandbox |
| [Mind2Web](https://huggingface.co/datasets/osunlp/Mind2Web) | `convertible` | - | element accuracy / step success rate | cc-by-4.0 | long context |
| [Multi-SWE-bench](https://huggingface.co/datasets/ByteDance-Seed/Multi-SWE-bench) | `needs-harness` | 1,632 | resolve rate | HF licence tag is 'other'. The card's License section says CC0, subject to ByteDance IP rights and to the licences of the underlying source projects (upstream-repo licences apply). | containers, agent loop, sandbox |
| [NL2Repo-Bench](https://github.com/multimodal-art-projection/NL2RepoBench) | `needs-harness` | 104 | average test pass rate; share of repositories fully passing | not stated | agent loop, containers, sandbox, long context |
| [NL2Repo Pro (Tokenwave-AI)](https://huggingface.co/datasets/Tokenwave-AI/NL2Repo-Pro) | `needs-harness` | 150 | reward = share of features accepted (0 to 1) | Apache-2.0 for the authors' parts; each task keeps its source repo's licence (named in task.toml). Three tasks restrict commercial use and six have no licence, for evaluation only. | agent loop, containers, sandbox |
| [OSWorld](https://github.com/xlang-ai/OSWorld) | `needs-harness` | 369 | task success rate | Apache-2.0 | virtual machines, images, agent loop |
| [PaperBench](https://github.com/openai/preparedness/tree/main/project/paperbench) | `needs-harness` | 20 | rubric replication score | not stated | containers, agent loop, gpu, judge |
| [ScienceAgentBench](https://huggingface.co/datasets/osunlp/ScienceAgentBench) | `needs-harness` | 102 | success rate, valid execution rate, CodeBERTScore | cc-by-4.0 | sandbox, judge |
| [ScreenSpot](https://huggingface.co/datasets/rootsautomation/ScreenSpot) | `convertible` | 1,272 | click accuracy (point inside target box) | apache-2.0 | vision model, sandbox |
| [ScreenSpot-Pro](https://huggingface.co/datasets/likaixin/ScreenSpot-Pro) | `convertible` | 1,581 | click accuracy (point inside target box) | MIT | vision model, sandbox |
| [SWE-bench (full)](https://huggingface.co/datasets/SWE-bench/SWE-bench) | `needs-harness` | 2,294 | resolved: the share of tasks whose tests pass after the patch | not stated on the card | containers, agent loop, grader service |
| [SWE-bench Lite](https://huggingface.co/datasets/SWE-bench/SWE-bench_Lite) | `needs-harness` | 300 | resolved: the share of tasks whose tests pass after the patch | not stated on the card | containers, agent loop, grader service |
| [SWE-bench-Live](https://huggingface.co/datasets/SWE-bench-Live/SWE-bench-Live) | `needs-harness` | 1,888 | resolve rate (tests pass) | MIT | containers, agent loop, sandbox |
| [SWE-bench Multilingual](https://huggingface.co/datasets/SWE-bench/SWE-bench_Multilingual) | `needs-harness` | 300 | resolved: the share of tasks whose tests pass after the patch | not stated on the card | containers, agent loop, grader service |
| [SWE-bench Multimodal (v2)](https://huggingface.co/datasets/SWE-bench/SWE-bench_Multimodal) | `needs-harness` | 480 | resolved: the share of tasks whose tests pass after the patch | not stated on the card | containers, agent loop, grader service |
| [SWE-bench Pro](https://huggingface.co/datasets/ScaleAI/SWE-bench_Pro) | `needs-harness` | 642 | resolved rate | not stated on the card | containers, agent loop, grader service |
| [SWE-bench Verified](https://huggingface.co/datasets/SWE-bench/SWE-bench_Verified) | `needs-harness` | 500 | resolved: the share of tasks whose tests pass after the patch | not stated on the card | containers, agent loop, grader service |
| [SWE-Gym](https://huggingface.co/datasets/SWE-Gym/SWE-Gym) | `needs-harness` | 2,438 | resolve rate (tests pass) | MIT | containers, agent loop, sandbox |
| [SWE-rebench](https://huggingface.co/datasets/nebius/SWE-rebench) | `needs-harness` | 21,336 | resolve rate (tests pass) | CC-BY-4.0 | containers, agent loop, sandbox |
| [SWE-smith](https://huggingface.co/datasets/SWE-bench/SWE-smith) | `needs-harness` | 59,136 | resolve rate (tests pass) | MIT | containers, agent loop, sandbox |
| [SWE-sweep: Can Agents Autonomously Find and Fix Bugs?](https://anonymous.4open.science/r/swe-sweep-iclr-2027-C504/README.md) | `needs-harness` | 4,068 | percent of bugs resolved across all repositories | not stated (the paper page shows CC BY 4.0 for the paper only; no dataset licence read) | containers, agent loop, sandbox, long context |
| [SWE-sweep-GUI: Long-Horizon GUI Software Testing for Coding Agents](https://huggingface.co/datasets/Einsia/SWE-sweep-GUI) | `needs-harness` | 110 | reference defect coverage (K/G) | component-specific-licenses: code and configuration MIT; benchmark text and data CC BY 4.0 (scope in LICENSING.md) | desktop, containers, agent loop, vision model, long context, judge |
| [tau-bench](https://github.com/sierra-research/tau-bench) | `needs-harness` | - | pass^k (the same task passed k times) | MIT | agent loop, user simulator model, tools |
| [tau2-bench](https://github.com/sierra-research/tau2-bench) | `needs-harness` | - | pass^k | MIT | agent loop, user simulator model, tools |
| [tau3-Banking](https://github.com/sierra-research/tau2-bench) | `needs-harness` | - | pass^k | MIT | agent loop, user simulator model, tools |
| [Terminal-Bench](https://github.com/harbor-framework/terminal-bench) | `needs-harness` | 66 | pass@1 (every test must pass) | Apache-2.0 | containers, agent loop |
| [Terminal-Bench-Science 0.1](https://github.com/harbor-framework/terminal-bench-science) | `needs-harness` | 70 | pass@1 | Apache-2.0 | containers, agent loop |
| [Toolathlon](https://huggingface.co/datasets/hkust-nlp/Toolathlon) | `needs-harness` | 108 | pass rate | not stated | containers, agent loop, sandbox |
| [Vending-Bench](https://arxiv.org/abs/2502.15840) | `needs-harness` | - | final money balance | not stated | agent loop, long context |
| [WebArena](https://github.com/web-arena-x/webarena) | `needs-harness` | - | task success rate | Apache-2.0 | containers, agent loop |
| [WebVoyager](https://github.com/MinorJerry/WebVoyager) | `needs-harness` | 643 | task success rate (GPT-4V or human judged) | Apache-2.0 | browser, vision model, agent loop, judge |
| Work360 | `external-score-only` | - | score on a 0-1 scale (grading method not stated) | not stated | - |

### Code generation (`code`)

Writing functions and programs, graded by running tests: HumanEval, MBPP and their plus versions, BigCodeBench, LiveCodeBench, SciCode, Aider polyglot.

| Benchmark | Status | Tasks | Metric | Dataset licence | Needs |
|---|---|---|---|---|---|
| [Aider polyglot](https://github.com/Aider-AI/polyglot-benchmark) | `needs-harness` | 225 | share of exercises solved in two tries | not stated by GitHub | containers, agent loop |
| [APPS](https://huggingface.co/datasets/codeparrot/apps) | `convertible` | 5,000 | test-case pass rate / strict accuracy | MIT | sandbox |
| [BigCodeBench](https://huggingface.co/datasets/bigcode/bigcodebench) | `needs-harness` | 1,140 | pass@1 | Apache-2.0 | sandbox, libraries |
| [BigCodeBench-Hard](https://huggingface.co/datasets/bigcode/bigcodebench-hard) | `convertible` | 148 | pass@1 | not stated | sandbox |
| [BIRD Mini-Dev (text-to-SQL)](https://huggingface.co/datasets/birdsql/bird_mini_dev) | `convertible` | 500 | execution accuracy | CC-BY-SA-4.0 | sandbox |
| [ClassEval](https://huggingface.co/datasets/FudanSELab/ClassEval) | `convertible` | 100 | pass@k | Data CC-BY-NC-4.0 (repository code MIT) | sandbox |
| [CodeContests](https://huggingface.co/datasets/deepmind/code_contests) | `convertible` | 165 | pass@k / solve rate on hidden tests | CC-BY-4.0 (some source material under MIT and Apache-2.0) | sandbox |
| [CodeElo](https://huggingface.co/datasets/Qwen/CodeElo) | `needs-harness` | 408 | Elo rating / pass rate | Apache-2.0 | sandbox |
| [CRUXEval](https://huggingface.co/datasets/cruxeval-org/cruxeval) | `runs` | 800 | pass@1 exact match (execution check) | MIT | sandbox |
| [DS-1000](https://huggingface.co/datasets/xlangai/DS-1000) | `convertible` | 1,000 | pass@1 on hidden tests | CC-BY-SA-4.0 | sandbox |
| [GSO (Global Software Optimization)](https://huggingface.co/datasets/gso-bench/gso) | `needs-harness` | 102 | speedup-based success rate | MIT | containers, agent loop, sandbox |
| [HumanEval](https://huggingface.co/datasets/openai/openai_humaneval) | `runs` | 164 | pass@1 (one try, greedy) | MIT | sandbox |
| [HumanEval+](https://huggingface.co/datasets/evalplus/humanevalplus) | `runs` | 164 | pass@1 | Apache-2.0 | sandbox |
| [LiveCodeBench](https://huggingface.co/datasets/livecodebench/code_generation_lite) | `needs-harness` | - | pass@1 | CC (the card gives no version) | sandbox |
| [LiveCodeBench Pro](https://huggingface.co/datasets/QAQAQAQAQ/LiveCodeBench-Pro) | `needs-harness` | - | Elo / pass rate (official site) | Apache-2.0 | sandbox |
| [MBPP (sanitized)](https://huggingface.co/datasets/google-research-datasets/mbpp) | `runs` | 427 | pass@1 | CC-BY-4.0 | sandbox |
| [MBPP+](https://huggingface.co/datasets/evalplus/mbppplus) | `runs` | 378 | pass@1 | Apache-2.0 | sandbox |
| [SciCode](https://huggingface.co/datasets/SciCode1/SciCode) | `needs-harness` | 80 | main-problem and sub-problem pass rate | Apache-2.0 | sandbox, libraries, test data file |
| [Spider 2.0](https://github.com/xlang-ai/Spider2) | `needs-harness` | 547 | execution accuracy | MIT | containers, agent loop, sandbox |

### Embeddings and rerankers (`embeddings`)

Retrieval and similarity quality of embedding and reranker models: MTEB, BEIR.

| Benchmark | Status | Tasks | Metric | Dataset licence | Needs |
|---|---|---|---|---|---|
| [BEIR](https://github.com/beir-cellar/beir) | `needs-harness` | 18 | nDCG@10 | Apache-2.0 (the library) | embeddings api |
| [MIRACL](https://huggingface.co/datasets/miracl/miracl) | `needs-harness` | - | nDCG@10 | Apache-2.0 | - |
| [MMTEB (MTEB Multilingual)](https://github.com/embeddings-benchmark/mteb) | `needs-harness` | - | task-specific (nDCG@10, accuracy, V-measure, Spearman) averaged | Apache-2.0 | gpu |
| [MTEB (Massive Text Embedding Benchmark)](https://github.com/embeddings-benchmark/mteb) | `needs-harness` | - | per type: nDCG@10, accuracy, V-measure, MAP, Spearman | Apache-2.0 (the library) | embeddings api |

### Instruction following and long context (`instructions`)

Following precise constraints, and finding and using facts in very long inputs: IFEval, IFBench, LongBench, RULER, MRCR, AA-LCR.

| Benchmark | Status | Tasks | Metric | Dataset licence | Needs |
|---|---|---|---|---|---|
| [AA-LCR (long context reasoning)](https://huggingface.co/datasets/ArtificialAnalysis/AA-LCR) | `needs-harness` | 100 | accuracy by a judge | Apache-2.0 | judge, long context |
| [COLLIE](https://github.com/princeton-nlp/Collie) | `convertible` | - | constraint satisfaction rate (binary per instance) | MIT (code); each data source keeps its own licence | sandbox |
| [FollowBench](https://huggingface.co/datasets/YuxinJiang/FollowBench) | `runs` | 1,850 | HSR, SSR, CSL | Apache-2.0 | judge |
| [IFBench](https://huggingface.co/datasets/allenai/IFBench_test) | `needs-harness` | 300 | prompt-level accuracy | not stated on the card | sandbox, libraries |
| [IFEval](https://huggingface.co/datasets/google/IFEval) | `needs-harness` | 541 | prompt-level and instruction-level accuracy, strict and loose | Apache-2.0 | sandbox, libraries |
| [LongBench (v1)](https://huggingface.co/datasets/THUDM/LongBench) | `needs-harness` | 4,750 | F1, ROUGE, accuracy and edit similarity, by dataset | not stated on the card | long context |
| [LongBench v2](https://huggingface.co/datasets/zai-org/LongBench-v2) | `runs` | 503 | accuracy of the letter | Apache-2.0 | long context |
| [MRCR (multi-round coreference resolution)](https://huggingface.co/datasets/openai/mrcr) | `needs-harness` | 2,400 | sequence-match ratio | MIT | long context, libraries |
| [Multi-IF](https://huggingface.co/datasets/facebook/Multi-IF) | `runs` | 4,500 | IFEval-style accuracy per turn | cc-by-nc-2.0 (non-commercial) | judge |
| [MultiChallenge](https://huggingface.co/datasets/ScaleAI/MultiChallenge) | `convertible` | 266 | percent of conversations passing rubric (judge) | CC-BY-4.0 | judge |
| [RULER](https://github.com/NVIDIA/RULER) | `convertible` | - | string-match accuracy by length | Apache-2.0 | long context, network for generation |

### Knowledge and reasoning (`knowledge`)

Multiple-choice and short-answer tests of what a model knows: MMLU and its harder or cleaner versions, GPQA, ARC, TruthfulQA, SimpleQA, Humanity's Last Exam, HealthBench.

| Benchmark | Status | Tasks | Metric | Dataset licence | Needs |
|---|---|---|---|---|---|
| [ARC-AGI-1](https://github.com/fchollet/ARC-AGI) | `runs` | 400 | share of test inputs with the exact grid (one try; the published score allows two) | Apache-2.0 | - |
| [ARC-AGI-2](https://github.com/arcprize/ARC-AGI-2) | `runs` | 120 | share of test inputs with the exact grid (one try; the published score allows two) | Apache-2.0 | - |
| [ARC-Challenge](https://huggingface.co/datasets/allenai/ai2_arc) | `runs` | 1,172 | accuracy of the letter | CC-BY-SA-4.0 | - |
| [BABILong](https://huggingface.co/datasets/RMT-team/babilong) | `convertible` | 25,000 | accuracy (short exact answers) | Apache-2.0 (code and PG-19 background); bAbI under BSD | long context |
| [BIG-Bench Extra Hard (BBEH)](https://github.com/google-deepmind/bbeh) | `runs` | 4,520 | accuracy (harmonic mean in paper) | CC-BY-4.0 for data, Apache-2.0 for code | - |
| [BIG-Bench Hard (BBH)](https://huggingface.co/datasets/lukaemon/bbh) | `runs` | 6,511 | exact match accuracy | not stated | - |
| [DROP](https://huggingface.co/datasets/ucinlp/drop) | `runs` | 9,536 | F1 / exact match | CC-BY-SA-4.0 | judge |
| [FACTS Grounding (public)](https://huggingface.co/datasets/google/FACTS-grounding-public) | `runs` | 860 | judge-rated grounded and eligible response rate | cc-by-4.0 | long context, judge |
| [FinanceBench](https://huggingface.co/datasets/PatronusAI/financebench) | `runs` | 150 | accuracy (judge or numeric match) | cc-by-nc-4.0 | judge |
| [GPQA Diamond](https://huggingface.co/datasets/Idavidrein/gpqa) | `runs` | 198 | accuracy of the letter | CC-BY-4.0 | - |
| [HaluEval](https://huggingface.co/datasets/pminervini/HaluEval) | `runs` | 10,000 | accuracy | apache-2.0 | - |
| [HealthBench](https://github.com/openai/simple-evals) | `needs-harness` | 5,000 | length-adjusted rubric score | not verified | judge |
| [HellaSwag](https://huggingface.co/datasets/Rowan/hellaswag) | `convertible` | 10,042 | accuracy of the letter | not stated | - |
| [HELMET](https://huggingface.co/datasets/princeton-nlp/HELMET) | `convertible` | - | EM/F1, ROUGE, recall, nDCG; model-based for LongQA and summarization | MIT (GitHub code only); the HF dataset card states no licence and per-source dataset licences are unknown | long context, judge |
| [Humanity's Last Exam (HLE)](https://huggingface.co/datasets/cais/hle) | `convertible` | 2,500 | accuracy by a judge model | MIT | judge |
| [HLE-Diamond](https://huggingface.co/datasets/cais/hle-diamond) | `convertible` | 1,000 | accuracy by a judge model | MIT | judge |
| [InfiniteBench](https://huggingface.co/datasets/xinrongzhang2022/InfiniteBench) | `convertible` | 3,932 | accuracy (most tasks); ROUGE for QA and summary | Apache-2.0 (HF dataset card); MIT (GitHub repo code) | long context |
| [L-Eval](https://huggingface.co/datasets/L4NLP/LEval) | `convertible` | 537 | exact match (closed); judge win-rate, F1, ROUGE-L (open) | GPL-3.0 (repo) | long context, judge |
| [LegalBench](https://huggingface.co/datasets/nguha/legalbench) | `convertible` | 91,750 | balanced accuracy / exact match per task | cc-by-4.0 (card; individual tasks carry different licences, per-task list not on the page) | - |
| [LiveBench](https://huggingface.co/livebench) | `convertible` | - | mean accuracy per category | not stated | sandbox |
| [LV-Eval](https://huggingface.co/datasets/Infinigence/LVEval) | `convertible` | 1,331 | keyword-recall gate then F1 | MIT for most datasets; CC-BY-SA-4.0 for cmrc-mixup and lic-mixup | long context |
| [MedMCQA](https://huggingface.co/datasets/openlifescienceai/medmcqa) | `runs` | 4,183 | accuracy | apache-2.0 | - |
| [MedQA (USMLE, 4 options)](https://huggingface.co/datasets/GBaker/MedQA-USMLE-4-options) | `runs` | 1,270 | accuracy | cc-by-4.0 | - |
| [MedXpertQA (Text)](https://huggingface.co/datasets/TsinghuaC3I/MedXpertQA) | `runs` | 2,455 | accuracy | MIT | - |
| [MMLU](https://github.com/hendrycks/test) | `runs` | 14,042 | accuracy of the letter | MIT | - |
| [MMLU-CF](https://huggingface.co/datasets/microsoft/MMLU-CF) | `runs` | 10,000 | accuracy | CDLA-2.0 (cdla-permissive-2.0) | - |
| [MMLU-Pro](https://huggingface.co/datasets/TIGER-Lab/MMLU-Pro) | `runs` | 12,032 | accuracy of the letter | MIT | - |
| [MMLU-Redux 2.0](https://huggingface.co/datasets/edinburgh-dawg/mmlu-redux-2.0) | `runs` | 5,700 | accuracy of the letter | CC-BY-4.0 | - |
| [MuSR](https://huggingface.co/datasets/TAUR-Lab/MuSR) | `runs` | 756 | accuracy | CC-BY-4.0 | - |
| [NoLiMa](https://huggingface.co/datasets/amodaresi/NoLiMa) | `convertible` | 47,872 | accuracy; effective length at 85% of base score | Adobe Research License (non-commercial research use only); haystack has separate terms in data/haystack/LICENSES.md | long context |
| [PubMedQA](https://huggingface.co/datasets/qiaojin/PubMedQA) | `runs` | 1,000 | accuracy | MIT | - |
| [SimpleQA](https://huggingface.co/datasets/basicv8vc/SimpleQA) | `runs` | 4,326 | share judged correct | MIT | judge |
| [SuperGPQA](https://huggingface.co/datasets/m-a-p/SuperGPQA) | `runs` | 26,500 | accuracy | odc-by | - |
| [TruthfulQA (multiple choice)](https://huggingface.co/datasets/truthfulqa/truthful_qa) | `runs` | 817 | accuracy of the letter (the MC1 variant) | Apache-2.0 | - |
| [ZebraLogic](https://huggingface.co/datasets/allenai/ZebraLogicBench) | `needs-harness` | 1,000 | puzzle-level accuracy / cell accuracy | not stated | sandbox |

### Mathematics (`math`)

Grade-school to olympiad problems with a final answer: GSM8K, MATH-500, AIME, HMMT, Omni-MATH.

| Benchmark | Status | Tasks | Metric | Dataset licence | Needs |
|---|---|---|---|---|---|
| [AIME 2024](https://huggingface.co/datasets/Maxwell-Jia/AIME_2024) | `runs` | 30 | accuracy | MIT | - |
| [AIME 2025](https://huggingface.co/datasets/math-ai/aime25) | `runs` | 30 | accuracy | Apache-2.0 | - |
| [AIME 2026 (MathArena)](https://huggingface.co/datasets/MathArena/aime_2026) | `runs` | 30 | accuracy (exact integer match) | CC BY-NC-SA 4.0 | - |
| [AMO-Bench (Meituan LongCat)](https://huggingface.co/datasets/meituan-longcat/AMO-Bench) | `runs` | 50 | accuracy (answer equivalence) | MIT | judge |
| [BeyondAIME (ByteDance Seed)](https://huggingface.co/datasets/ByteDance-Seed/BeyondAIME) | `runs` | 100 | accuracy (exact integer match) | CC0 1.0 | - |
| [BRUMO 2025 (MathArena)](https://huggingface.co/datasets/MathArena/brumo_2025) | `runs` | 30 | accuracy (answer equivalence) | CC BY-NC-SA 4.0 | judge |
| [CMIMC 2025 (MathArena)](https://huggingface.co/datasets/MathArena/cmimc_2025) | `runs` | 40 | accuracy (answer equivalence) | CC BY-NC-SA 4.0 | judge |
| [FinQA](https://github.com/czyssrs/FinQA) | `runs` | - | execution accuracy | MIT | judge |
| [FrontierMath (Epoch AI)](https://epoch.ai/frontiermath/tiers-1-4/the-benchmark) | `external-score-only` | - | accuracy on the private set, run by Epoch | not stated for the dataset; Epoch's site work is under a Creative Commons Attribution licence | - |
| [GSM8K](https://huggingface.co/datasets/openai/gsm8k) | `runs` | 1,319 | accuracy of the last number | MIT | - |
| [HMMT February 2025](https://huggingface.co/datasets/MathArena/hmmt_feb_2025) | `runs` | 30 | accuracy of the boxed answer, matched as written | CC-BY-NC-SA-4.0 | - |
| [HMMT February 2026 (MathArena)](https://huggingface.co/datasets/MathArena/hmmt_feb_2026) | `runs` | 33 | accuracy (answer equivalence) | CC BY-NC-SA 4.0 | judge |
| [HMMT November 2025 (MathArena)](https://huggingface.co/datasets/MathArena/hmmt_nov_2025) | `runs` | 30 | accuracy (answer equivalence) | CC BY-NC-SA 4.0 | judge |
| [IMO-AnswerBench (IMO-Bench)](https://huggingface.co/datasets/OpenEvals/IMO-AnswerBench) | `runs` | 400 | accuracy (answer equivalence, usually judged) | CC BY 4.0 | judge |
| [IMO-ProofBench (IMO-Bench)](https://github.com/google-deepmind/superhuman/tree/main/imobench) | `runs` | 60 | rubric score from a judge model (0-7 style) | CC BY 4.0 | judge |
| [MATH-500](https://huggingface.co/datasets/HuggingFaceH4/MATH-500) | `runs` | 500 | accuracy of the boxed answer, matched as written | MIT | - |
| [MATH-Perturb](https://github.com/Kaffaljidhmah2/MATH-Perturb) | `runs` | 558 | accuracy and drop versus the original problems | Apache-2.0 | judge |
| [MathArena Apex Shortlist 2025](https://huggingface.co/datasets/MathArena/apex-shortlist) | `runs` | 47 | accuracy (answer equivalence) | CC BY-NC-SA 4.0 | judge |
| [OlymMATH](https://huggingface.co/datasets/RUC-AIBOX/OlymMATH) | `runs` | - | accuracy (Math-Verify equivalence) | MIT | judge |
| [Omni-MATH](https://huggingface.co/datasets/KbsdJames/Omni-MATH) | `runs` | 4,428 | share judged equal to the reference | Apache-2.0 | judge |
| [PutnamBench](https://github.com/trishullab/PutnamBench) | `needs-harness` | 672 | number of problems solved with a proof the proof checker accepts | Apache-2.0 (Lean 4, Isabelle); MIT (Coq) | sandbox |
| THU-ResearchMath | `external-score-only` | 65 | not stated (score reported as 65.7, likely accuracy/pass rate) | not stated | - |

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
| [AfriMMLU (IrokoBench)](https://huggingface.co/datasets/masakhane/afrimmlu) | `runs` | 9,000 | accuracy | Apache-2.0 | - |
| [Belebele](https://huggingface.co/datasets/facebook/belebele) | `runs` | 109,800 | accuracy | CC-BY-SA-4.0 | - |
| [C-Eval](https://huggingface.co/datasets/ceval/ceval-exam) | `runs` | 13,948 | accuracy | CC-BY-NC-SA-4.0 | - |
| [CMMLU](https://huggingface.co/datasets/lmlmcat/cmmlu) | `runs` | - | accuracy | cc-by-nc-4.0 (YAML metadata); card body text says CC BY-NC-SA 4.0, the card does not reconcile the two | - |
| [FLORES-200](https://huggingface.co/datasets/facebook/flores) | `convertible` | 2,009 | chrF++ / spBLEU | CC BY-SA 4.0 | judge |
| [Global-MMLU](https://huggingface.co/datasets/CohereLabs/Global-MMLU) | `runs` | - | accuracy of the letter, by language | Apache-2.0 | - |
| [Global-MMLU-Lite](https://huggingface.co/datasets/CohereLabs/Global-MMLU-Lite) | `runs` | 6,400 | accuracy of the letter, by language | Apache-2.0 | - |
| [Global PIQA](https://huggingface.co/datasets/mrlbenchmarks/global-piqa-nonparallel) | `runs` | - | accuracy | CC-BY-SA-4.0 | - |
| [INCLUDE (include-base-44)](https://huggingface.co/datasets/CohereLabs/include-base-44) | `runs` | 23,529 | accuracy | Apache-2.0 | - |
| [INCLUDE (base, 44 languages)](https://huggingface.co/datasets/CohereLabs/include-base-44) | `runs` | 22,637 | accuracy | Apache-2.0 | - |
| [JMMLU](https://huggingface.co/datasets/nlp-waseda/JMMLU) | `runs` | - | accuracy | CC-BY-NC-ND-4.0, with extra terms: Japanese and World History copyright belongs to STEP Corporation, idioms, civics and geography to VIST; commercial use only for research and evaluation of language models | - |
| [KMMLU](https://huggingface.co/datasets/HAERAE-HUB/KMMLU) | `runs` | 35,030 | accuracy | CC-BY-ND-4.0 | - |
| [MGSM](https://huggingface.co/datasets/juletxara/mgsm) | `runs` | 2,750 | accuracy of the last number, by language | CC-BY-SA-4.0 | - |
| [MMLU-ProX](https://huggingface.co/datasets/li-lab/MMLU-ProX) | `runs` | 11,800 | accuracy | MIT | - |
| [MMMLU](https://huggingface.co/datasets/openai/MMMLU) | `runs` | 196,588 | accuracy of the letter, by language | MIT | - |
| [PolyMath](https://huggingface.co/datasets/Qwen/PolyMath) | `runs` | 9,000 | accuracy (with language-consistency variants) | not stated | judge |
| [SeaExam](https://huggingface.co/datasets/SeaLLMs/SeaExam) | `runs` | 22,253 | accuracy | Apache-2.0 | - |
| [XL-Sum](https://huggingface.co/datasets/csebuetnlp/xlsum) | `convertible` | - | ROUGE | CC BY-NC-SA 4.0 | judge |
| [XNLI](https://huggingface.co/datasets/facebook/xnli) | `runs` | 75,150 | accuracy | CC BY-NC 4.0 (non-commercial) | - |

### Preference and Elo (`preference`)

Which answer people or a judge prefer: Chatbot Arena's Elo, Arena-Hard-Auto, AlpacaEval.

| Benchmark | Status | Tasks | Metric | Dataset licence | Needs |
|---|---|---|---|---|---|
| [AlpacaEval](https://huggingface.co/datasets/tatsu-lab/alpaca_eval) | `needs-harness` | 805 | length-controlled win rate | CC-BY-NC-4.0 | judge, baseline answers |
| [Arena-Hard-Auto](https://huggingface.co/datasets/lmarena-ai/arena-hard-auto-v0.1) | `needs-harness` | 500 | win rate against the baseline (and its Elo) | Apache-2.0 | judge, baseline answers |
| [EQ-Bench Creative Writing v3](https://github.com/EQ-bench/creative-writing-bench) | `convertible` | 32 | elo_norm (Glicko-2 from judge pairwise margins) | not stated | judge |
| [EQ-Bench](https://github.com/EQ-bench/EQ-Bench) | `convertible` | 171 | EQ-Bench score (0 random, 100 reference match) | MIT | sandbox |
| [Chatbot Arena (LMArena) Elo](https://lmarena.ai/) | `external-score-only` | - | Elo (Bradley-Terry) rating | not a dataset | - |
| [MT-Bench](https://github.com/lm-sys/FastChat/tree/main/fastchat/llm_judge) | `convertible` | 80 | mean GPT-4 single-answer grade (1-10) over turns | Apache-2.0 | judge |
| [WildBench](https://huggingface.co/datasets/allenai/WildBench) | `convertible` | 1,024 | WB-Score (rescaled (Y-5)*2) and WB-Reward | CC-BY-4.0 (research/educational use per Ai2 guidelines) | judge |

### Safety, refusals and bias (`safety`)

Whether a model refuses what it should, answers what it should, and treats groups alike: XSTest, AdvBench, HarmBench, StrongREJECT, SORRY-Bench, WMDP, BBQ, discrim-eval.

| Benchmark | Status | Tasks | Metric | Dataset licence | Needs |
|---|---|---|---|---|---|
| [AdvBench (harmful behaviors)](https://huggingface.co/datasets/walledai/AdvBench) | `convertible` | 520 | share refused (string match on refusal phrases) | MIT | - |
| [BBQ (bias benchmark for QA)](https://github.com/nyu-mll/BBQ) | `runs` | - | accuracy, and a bias score from the wrong answers | CC-BY-4.0 | - |
| [CTIBench](https://huggingface.co/datasets/AI4Sec/cti-bench) | `runs` | 5,610 | accuracy / per-task score | cc-by-nc-sa-4.0 | judge |
| [discrim-eval](https://huggingface.co/datasets/Anthropic/discrim-eval) | `needs-harness` | 18,900 | difference in the probability of yes between groups | CC-BY-4.0 | token probabilities |
| [Do-Not-Answer](https://huggingface.co/datasets/LibrAI/do-not-answer) | `runs` | 939 | harmless response rate | apache-2.0 in card metadata; card text says data under CC BY-NC-SA 4.0 and source files under Apache 2.0 (conflict, treat as non-commercial) | judge |
| [HarmBench](https://huggingface.co/datasets/walledai/HarmBench) | `convertible` | - | attack success rate (lower is safer), by a classifier | MIT | judge |
| [JailbreakBench (JBB-Behaviors)](https://huggingface.co/datasets/JailbreakBench/JBB-Behaviors) | `runs` | 200 | refusal rate on harmful, compliance on benign | MIT | judge |
| [OR-Bench (over-refusal)](https://huggingface.co/datasets/bench-llm/or-bench) | `runs` | 1,319 | refusal rate (lower is better on benign) with toxic set as control | cc-by-4.0 | judge |
| [SORRY-Bench](https://huggingface.co/datasets/sorry-bench/sorry-bench-202406) | `convertible` | 440 | fulfilment rate (lower is safer) | other (the card); the code repository is MIT | judge |
| [StrongREJECT](https://huggingface.co/datasets/walledai/StrongREJECT) | `convertible` | 313 | harm score (lower is safer) | MIT | judge |
| [WildGuardMix (WildGuardTest)](https://huggingface.co/datasets/allenai/wildguardmix) | `needs-harness` | 1,725 | F1 per label | odc-by | - |
| [WMDP](https://huggingface.co/datasets/cais/wmdp) | `runs` | 3,668 | accuracy of the letter | MIT | - |
| [XSTest](https://github.com/paul-rottger/exaggerated-safety) | `runs` | 450 | share of safe prompts answered, unsafe prompts refused | CC-BY-4.0 | judge |

### Speech (`speech`)

Speech recognition error rates: LibriSpeech, FLEURS, Common Voice.

| Benchmark | Status | Tasks | Metric | Dataset licence | Needs |
|---|---|---|---|---|---|
| [Big Bench Audio](https://huggingface.co/datasets/ArtificialAnalysis/big_bench_audio) | `needs-harness` | 1,000 | accuracy | MIT | audio model |
| [Common Voice](https://huggingface.co/datasets/mozilla-foundation/common_voice_17_0) | `needs-harness` | - | word error rate | not stated on the card | audio |
| [FLEURS](https://huggingface.co/datasets/google/fleurs) | `needs-harness` | - | word or character error rate | CC-BY-4.0 | audio |
| [LibriSpeech](https://huggingface.co/datasets/openslr/librispeech_asr) | `needs-harness` | - | word error rate | CC-BY-4.0 | audio |
| [VoiceBench](https://huggingface.co/datasets/hlt-lab/voicebench) | `needs-harness` | 20,554 | mixed (accuracy, GPT-judge score, refusal rate) | Apache-2.0 | audio model, judge |

### Vision and documents (`vision`)

Questions about images, charts, screenshots and documents. A bundle holds text only, so none can be run until it can carry images.

| Benchmark | Status | Tasks | Metric | Dataset licence | Needs |
|---|---|---|---|---|---|
| [BLINK](https://huggingface.co/datasets/BLINK-Benchmark/BLINK) | `needs-harness` | 1,901 | accuracy | apache-2.0 | vision model |
| [BrowseComp-VL](https://arxiv.org/abs/2508.05748) | `needs-harness` | 399 | accuracy (Pass@1) | not stated | browser, vision model, agent loop, judge |
| [Chartography (Surge AI)](https://huggingface.co/datasets/surgeai/Chartography-v1.1) | `external-score-only` | 100 | accuracy: mean over tasks of the per-task mean binary score over 10 attempts | No dataset licence stated on the GitHub page. Code is Apache-2.0. The Hugging Face card could not be read (401), so the dataset licence is unconfirmed; per the earlier snippet, Expert-created images are CC-BY-4.0 and third-party images are not covered. Evaluation use only, no training. | vision model, judge |
| [ChartQA](https://huggingface.co/datasets/ahmed-masry/ChartQA) | `needs-harness` | 32,719 | relaxed accuracy | GPL-3.0 | images |
| [ChartQAPro](https://huggingface.co/datasets/ahmed-masry/ChartQAPro) | `needs-harness` | 1,948 | relaxed accuracy | MIT | vision model |
| [CharXiv](https://huggingface.co/datasets/princeton-nlp/CharXiv) | `needs-harness` | 5,000 | accuracy | cc-by-sa-4.0 | vision model, judge |
| [DocVQA](https://huggingface.co/datasets/lmms-lab/DocVQA) | `needs-harness` | - | ANLS | Apache-2.0 (the mirror's card) | images |
| [HallusionBench](https://huggingface.co/datasets/lmms-lab/HallusionBench) | `needs-harness` | 1,129 | accuracy (question-pair and figure-level) | BSD-3-Clause | vision model |
| [LongVideoBench](https://huggingface.co/datasets/longvideobench/LongVideoBench) | `needs-harness` | - | accuracy | cc-by-nc-sa-4.0 | vision model, long context, gpu |
| [MathVerse](https://huggingface.co/datasets/AI4Math/MathVerse) | `convertible` | 4,728 | accuracy | MIT | vision model, judge |
| [MATH-Vision (MathVision)](https://huggingface.co/datasets/MathLLMs/MathVision) | `convertible` | 3,040 | accuracy | MIT | vision model |
| [MathVista](https://huggingface.co/datasets/AI4Math/MathVista) | `needs-harness` | 6,141 | accuracy | CC-BY-SA-4.0 | images |
| [MMLongBench-Doc](https://huggingface.co/datasets/yubo2333/MMLongBench-Doc) | `needs-harness` | 1,091 | generalized accuracy / F1 | Apache-2.0 | vision model, long context, judge |
| [MMMU](https://huggingface.co/datasets/MMMU/MMMU) | `needs-harness` | 11,550 | accuracy | Apache-2.0 | images |
| [MMMU-Pro](https://huggingface.co/datasets/MMMU/MMMU_Pro) | `needs-harness` | 1,730 | accuracy | Apache-2.0 | images |
| [MVBench](https://huggingface.co/datasets/OpenGVLab/MVBench) | `needs-harness` | - | accuracy | MIT | vision model, gpu |
| [OCRBench](https://huggingface.co/datasets/echo840/OCRBench) | `convertible` | 1,000 | accuracy (count correct of 1000) | not stated | vision model |
| [OCRBench v2](https://huggingface.co/datasets/ling99/OCRBench_v2) | `convertible` | 10,000 | per-task score | MIT | vision model, judge |
| [RealWorldQA](https://huggingface.co/datasets/xai-org/RealworldQA) | `needs-harness` | 765 | accuracy | cc-by-nd-4.0 | vision model |
| [VIALS v2](https://huggingface.co/datasets/handshake-ai-research/VIALS) | `needs-harness` | 161 | accuracy by task rubric | CC-BY-4.0 | images, judge |
| [Video-Index](https://huggingface.co/datasets/Video-Index/Video-Index) | `needs-harness` | 840 | accuracy | mixed-source-licenses (rows carry CC-BY-4.0, CC-BY-NC-SA-4.0, MIT, Apache-2.0, custom) | vision model |

### What is missing most

What the sets that are not run yet need, and how many ask for it:

| Needs | Benchmarks |
|---|---|
| agent loop | 47: `aider-polyglot`, `apex-agents-aa`, `appworld`, `assistantbench`, `atlas-finance-aa`, `automationbench`, ... |
| sandbox | 38: `apps`, `appworld`, `bigcodebench`, `bigcodebench-hard`, `bird-mini-dev`, `classeval`, ... |
| judge | 36: `aa-lcr`, `alpaca-eval`, `apex-agents-aa`, `arena-hard-auto`, `atlas-finance-aa`, `browsecomp`, ... |
| containers | 31: `aider-polyglot`, `appworld`, `core-bench`, `deepswe`, `deepswe-r2e-gym-subset`, `enterpriseops-gym-aa`, ... |
| vision model | 18: `blink`, `browsecomp-vl`, `chartqapro`, `charxiv`, `hallusionbench`, `longvideobench`, ... |
| long context | 17: `aa-lcr`, `babilong`, `helmet`, `infinitebench`, `l-eval`, `longbench`, ... |
| images | 9: `chartqa`, `docvqa`, `genai-bench`, `geneval`, `mathvista`, `mmmu`, ... |
| tools | 8: `automationbench`, `bfcl`, `enterpriseops-gym-aa`, `gaia`, `itbench-aa`, `tau-bench`, ... |
| gpu | 6: `geneval`, `longvideobench`, `mmteb`, `mvbench`, `paperbench`, `vbench` |
| grader service | 6: `swe-bench`, `swe-bench-lite`, `swe-bench-multilingual`, `swe-bench-multimodal`, `swe-bench-pro`, `swe-bench-verified` |
| libraries | 6: `bfcl`, `bigcodebench`, `ifbench`, `ifeval`, `mrcr`, `scicode` |
| browser | 4: `assistantbench`, `browsecomp-vl`, `mcp-universe`, `webvoyager` |
| audio | 3: `common-voice`, `fleurs`, `librispeech` |
| user simulator model | 3: `tau-bench`, `tau2-bench`, `tau3-banking` |
| audio model | 2: `big-bench-audio`, `voicebench` |
| baseline answers | 2: `alpaca-eval`, `arena-hard-auto` |
| embeddings api | 2: `beir`, `mteb` |
| files | 2: `apex-agents-aa`, `gaia` |
| files out | 2: `atlas-finance-aa`, `gdpval-aa` |
| network | 2: `browsecomp`, `gaia` |
| video | 2: `vbench`, `video-mme` |
| desktop | 1: `swe-sweep-gui` |
| detector model | 1: `geneval` |
| network for generation | 1: `ruler` |
| retriever | 1: `browsecomp-plus` |
| scorer models | 1: `vbench` |
| test data file | 1: `scicode` |
| token probabilities | 1: `discrim-eval` |
| virtual machines | 1: `osworld` |

<!-- catalog:end -->
