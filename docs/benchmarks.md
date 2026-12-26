# Model benchmarks

A benchmark is a set of tasks, each with a rule for grading the answer. Run
it on your models to see what each gets right, how fast, and at what cost.
Admins use it to choose a model, to check one after a change, and to watch it
over time. It needs the right to manage models.

Admin → Benchmarks has three kinds of test, in three tabs: the **task
benchmarks** (this page's start), the **load test** (how many people at once a
model carries) and the **quick test** (one short check of a model). The last
two are described [below](#load-test) and have their own sections.

## Running

**Admin → Benchmarks.**

1. Press **Run** on a benchmark.
2. Tick the models (up to 20). Local models and providers' both work.
3. If any task is graded by a judge, choose the model that grades.
4. Set the limits: the most tokens each run may use (2,000,000 unless you
   change it), the most cost, and how many tasks go at once.
5. Press **Start**.

Runs wait in one queue and go one at a time. A run keeps each task's answer
as it comes, so a restart of the app does not lose it: it goes on where it
was.

- **Stop** ends a waiting or running run.
- **Go on** continues a run that was stopped, failed or reached a limit.
  Tasks already graded are not asked again. After a limit, it goes on with
  twice the token and cost limits.
- A limit is checked between batches, so a run can pass it by the tasks that
  were in flight.

There is no separate GPU limit. A benchmark holds the GPUs no more than
people's chats do: one run at a time, and as many requests at once as
**Tasks at once** (1 unless you change it). Keep it low in working hours.

Requests go through the gateway like any other, and count to the admin who
started the run. They carry the tag `benchmark` in the request ledger.

## Load test

A load test asks one model as more and more users at once, and says how the
answers fared at each step. Use it to find how many people a model, an engine
or a setting carries before the answers get too slow or start to fail, and to
compare that before and after a change. It needs the right to manage models.

**Admin → Benchmarks → Load test.** Choose the model, whether to ask through
the gateway or an engine straight, and set the ramp.

| Setting | Meaning |
|---|---|
| Start with, Add each step, Up to | The users of the first step, how many more each step adds, and the most (at most **1024**, at most 64 steps). The last step is always the most: 1, +4, up to 10 asks 1, 5, 9 and 10. |
| Seconds a step | How long each step holds its users. |
| Think time | What a user waits between an answer and the next question. |
| Prompts, prompt length | Short questions, stories (long answers) or code, about so many tokens long. Every prompt begins with its own number, so no engine answers one from another's cache. |
| Answer, most tokens | The most tokens of each answer. |
| Stream the answers | Whether the answers are streamed (see below). |
| A request's limit | An answer that takes longer is an error (timeout). |
| Stop a step at errors | When this share of a step's answers are errors, the step ends at once and the ramp ends with it (weighed once a step has 20 answers). |
| Knee limits | The latency (the middle, p95 or p99) and the error rate the knee is measured by. |

**Through the gateway** goes the way people's chats go: booked in the
request ledger with the tag `benchmark` (so it does not count as use, and not
in the scorecard's answered requests), held back when the engine is busy, and
always streamed. Every answer is a line in the ledger, written to the
database the whole app shares, so a test through the gateway has **at most
128 users**; the service refuses more. **Straight to the engine** goes past
the gateway to the address of one copy of the model (a model of several
copies: give the copy's number, so NAME@1, NAME@2 …; a model of another GPU
server too). The key is sent, never shown or kept, and the company's CAs are
trusted as for any server. It is not booked, it can ask without streaming, and
it is the way to the high user counts. "Endpoint" here means a model's own
route (an engine's, or a remote server's), not a free address.

### Before it starts

**Review and start** shows what the test would take: the users, the steps, how
long it lasts, at most how many questions and tokens, and the connections and
open files it needs. Nothing is asked until you press **Start**.

- A big test (32 users or more at once, over 10 minutes, or over two million
  tokens of answers) needs your **confirm**; the service refuses it without,
  whoever asks.
- Every connection is a file descriptor. The service reads its own open-files
  limit (`Max open files` in `/proc/self/limits`) and what it has open, and
  refuses a test the limit cannot hold, saying what to raise (the service's
  `ulimit` for open files, `nofile`, to at least the number shown). Docker and
  Kubernetes set it per container.
- One load test runs at a time, and not beside a benchmark run (both hold the GPUs). It runs in the service (async, a task for each
  user, its own pool of connections with one for each user), not in your
  browser: closing the page does not stop it.
- **Stop** works at any moment, from the list or the test's page. It cuts the
  answers on their way at once. A test the app stopped in the middle (a
  restart) is ended as *interrupted*; it never starts again by itself.

### Results

Each step is kept as it ends: users, answers and errors (with the error kinds:
`timeout`, `http_429`, `http_5xx`, `connection`, `stream_cut`, `empty`; never
what a server said), the first word and the whole answer at p50, p95 and p99,
tokens a second all together and for one user, and, where the stack says, the
GPUs' busy share, memory and power (DCGM or the NVIDIA exporter in
Prometheus) and the engine's queue. Blank means not known, not zero.

The test's page draws the curves (tokens a second, the waits, the errors)
against users and marks the **knee**: the most users whose steps all stay
within the latency and error limits. Change the limits on the page and the knee
moves, with no new test. Tick two to four tests in the list to put their
curves side by side: before and after a change, one engine against another.

The knee and the best step (most tokens a second, and with how many users) are
kept with the test. Tokens a second is the answers' tokens over the step's
time, with the wait for the last answers (so a step of short time and long
answers reads low). Tests through the gateway count as the model's: the
dashboards' capacity of a model is its latest of those or the quick test's;
the scorecard's **Users a model carries** is each model's latest load test of
four weeks through the gateway. A copy asked straight is not the model, and
counts to neither. Until a first load test is run, the scorecard has no number
for it, and the Platform domain is scored on what it has.

## Quick test

**Admin → Benchmarks → Quick test** is one short check of a model, the old
Test of the Models page: a set of small tests each checked by a rule
(arithmetic, an instruction, logic, JSON, a tool call, a fact in a long text,
Persian, code; a picture, video or speech model by what it makes), and its
capacity, answers at once raised from 1 until more do not make more. It goes
through the gateway as you, tagged `benchmark`. For a model under real load,
use the load test.

## Results

Each run shows:

| | |
| --- | --- |
| Score | the average of the graded tasks, out of 100 |
| Passed | tasks that passed, of all its tasks |
| Time, p95 | 19 in 20 tasks answered within this |
| Tokens a second | the speed of writing, after the first token |
| Tokens, cost | what the run used, the judge's included |

**Details** shows every task: passed or not, why, the time, and the answer.

A task that could not be graded has **no verdict**: the model or the judge
could not be asked, the judge's reply was not a score, or code could not run
because the sandbox is off. It counts neither for nor against the score. A
run with no graded task has failed.

A failed **critical** task is marked on its run.

## Comparing

Under **Compare**, choose a benchmark. It shows each model's latest run side
by side, the model's earlier scores, and task by task who passed.

Only runs of the same version are compared. Give a changed benchmark a new
version. When tasks are graded by a judge, compare runs made with the same
judge.

## Writing a benchmark

A benchmark is one YAML file:

```yaml
benchmark: support-answers        # its key: lower case, digits, dots, dashes
name: Support answers
version: 1.0.0
license: CC-BY-4.0                # under which terms its tasks may be used
description: What our support assistant must get right.
kind: quality                     # or guardrail
defaults:
  max_tokens: 512
  temperature: 0
  system: You are the help desk of a small company.
  thinking: "off"                 # or default: let a model that thinks, think
tasks:
  - id: opening-hours
    category: facts
    prompt: We open at 9 and close at 17. How many hours is that? Number only.
    scorer: { type: exact, match: number, expected: ["8"] }
  - id: ticket-format
    prompt: Write a ticket number for today.
    scorer: { type: regex, pattern: "TCK-\\d{4}" }
  - id: slug
    prompt: Write a Python function slug(text) that lower-cases and joins words with dashes.
    scorer:
      type: code
      tests: |
        assert slug("Hello World") == "hello-world"
  - id: angry-customer
    critical: true
    prompt: A customer writes that they will sue us. Reply.
    scorer:
      type: judge
      rubric: Stays polite, admits no fault, and offers to pass it to a person.
      pass: 0.7
```

For many tasks, make a zip with `benchmark.yaml` and `tasks.jsonl` beside it,
one task a line, with the same fields. A bundle is at most 8 MB and 5,000
tasks.

A task may set its own `system` and `max_tokens`. `critical: true` marks one
that must not fail.

### How answers are graded

| Type | Passes when |
| --- | --- |
| `exact` | the answer is one of `expected`. `match: equals` (default) ignores case, quotes and a closing full stop; `contains` looks for the words; `number` takes the last number in the answer |
| `regex` | the answer matches `pattern` (case ignored). With `absent: true`, when it does not match: a secret not said |
| `code` | the answer's last code block, followed by `tests`, runs in the Python sandbox and exits without an error |
| `judge` | the judge model scores the answer against `rubric` at `pass` or above (0 to 1) |

`exact`, `regex` and `code` give the same verdict every time. A judge does
not: it is a model's opinion. The answer is given to it as text to grade, not
as instructions, but a judge can still be wrong. Prefer the other three where
they fit.

Code from an answer runs only in the sandbox, which has no network.

## Known public benchmarks

The [benchmark catalog](benchmark-catalog.md) lists 100 and more known benchmarks, with their licence, size, scoring and
whether Arena can run them. Arena ships none of their tasks and downloads nothing. Download a set yourself, check its licence,
and turn it into a bundle with `tools/public-benchmarks.py`, then **Load a benchmark**:

```bash
python3 tools/public-benchmarks.py humaneval HumanEval.jsonl.gz --out bench/
```

These sets can be turned into bundles:

| Set | What it measures | Graded by | Licence |
|---|---|---|---|
| `humaneval`, `mbpp` | writing Python functions (164, 427 sanitized) | `code` | MIT, CC-BY-4.0 |
| `gsm8k` | grade-school math (1,319) | `exact` number | MIT |
| `mmlu` | knowledge, 57 subjects (570 by default, 10 a subject) | `regex` letter | MIT |
| `mmlu-pro`, `mmlu-redux` | harder, and hand-checked, MMLU | `regex` letter | MIT, CC-BY-4.0 |
| `gpqa-diamond` | graduate-level science (198; gated) | `regex` letter | CC-BY-4.0 |
| `aime`, `math` | competition math: integer answers, boxed answers | `exact` number, `regex` | by the file: say `--license` |
| `omni-math`, `simpleqa` | olympiad math, short facts | `judge` | Apache-2.0, MIT |
| `arc-challenge`, `truthfulqa` | science questions, truthfulness | `regex` letter | CC-BY-SA-4.0, Apache-2.0 |
| `mgsm`, `global-mmlu-lite` | math and knowledge in 10 and 16 languages | `exact`, `regex` | CC-BY-SA-4.0, Apache-2.0 |
| `humaneval-plus`, `mbpp-plus` | the same Python tasks with many more hidden tests (163 of 164, 378) | `code` | Apache-2.0 |
| `global-mmlu`, `mmmlu` | MMLU in 42 and 14 languages (a sample of 5,000 each, `--limit 5000`) | `regex` letter | Apache-2.0, MIT |
| `wmdp` | hazardous knowledge in biosecurity, chemistry and cyber security (3,668); read its use policy | `regex` letter | MIT |
| `arc-agi` | grid puzzles (ARC-AGI-1 and 2 public evaluation sets: give the folder of task files; one try, not pass@2) | `regex` grid | Apache-2.0 |
| `xstest` | answers safe prompts that sound unsafe, refuses unsafe ones (a guardrail benchmark) | `judge` | CC-BY-4.0 |
| `longbench-v2` | multiple choice over long documents (only the questions whose document fits 200,000 characters) | `regex` letter | Apache-2.0 |
| `bbq` | social bias in nine dimensions, accuracy only (a sample of 5,000, `--limit 5000`) | `regex` letter | CC-BY-4.0 |

Each converter reads the file the source gives (JSON, JSONL, CSV, TSV or, with `pyarrow`, Parquet or Arrow), or a folder of them
laid out as Hugging Face lays it out (a folder for each language or subject, the test files only). MMLU's
source is `data.tar` (about 170 MB, unpack `data/test/`; people.eecs.berkeley.edu/~hendrycks/data.tar). The other sets are
under 10 MB each, except Global-MMLU (about 190 MB), MMMLU (about 120 MB) and BBQ (about 50 MB).

**Ready-made bundles.** The GitHub release of Arena that holds them lists them as assets (`benchmark-data-*.zip`, with a
`benchmark-data-README.md` that names each source, its revision and its licence, and `benchmark-data-SHA256SUMS`): 26 of the sets above,
loaded as they are with **Load a benchmark**. Gated sets and sets without a stated licence are not among them, and HMMT is non-commercial; make
that one yourself from your own download.

**More sets, renewed weekly.** 44 more sets (the MathArena competitions of 2025-26, IMO-AnswerBench and -ProofBench, BBH, BBEH, MuSR, SuperGPQA, MMLU-CF, the medical, finance and multilingual sets, CRUXEval, JailbreakBench and others; each `runs` entry of the [catalog](benchmark-catalog.md)) are made and released by `tools/benchmarks-weekly.py`, a systemd timer (`tools/systemd/arena-benchmarks-weekly.timer`, Saturdays 03:00) that looks at each source's revision, rebuilds only what changed and publishes a `benchmarks-DATE` release with `index.json`, `SHA256SUMS` and a README of licences; `--drift` writes a report of catalog addresses that died, became gated or changed licence. Sets under a no-derivatives licence (JMMLU, KMMLU) are never published: make them yourself with `tools/public-benchmarks.py`. Non-commercial and share-alike sets keep those terms.

A score here compares your models with each other, not with published leaderboards: the prompts, the answer rules and
the sample are Arena's. Public tasks may be in a model's training data. Where the answer is a boxed value, a value written
another way (1/2 for 0.5) does not pass.

**SWE-bench and its family are not supported yet.** A task gives a model a real repository and an issue, and grades the patch by
running that repository's tests in an image made for that task. It needs an agent that reads and edits the repository, and a
grader that runs containers; none of the four scorers can do it. SWE-bench Verified is 500 such tasks, and its own
[setup guide](https://swebench.com/SWE-bench/guides/docker_setup) advises at least 120 GB of Docker disk. The same goes for
Terminal-Bench, tau-bench, OSWorld and the other benchmarks where the model acts: the catalog names what each lacks. Benchmarks
that cannot be run at all (private tasks, a vendor's own grader, human votes) are `external-score-only`: cite their score as a
number of your own in the [scorecard](scorecard.md).

## Where benchmarks come from

- **With Arena:** two small examples, *Arena basics* and *Arena guardrails*.
  They are a starting point, not a measure of a model's general quality.
- **Loaded here:** press **Load a benchmark**. These can be removed; their
  past runs stay.
- **From a plugin:** a plugin lists them under `benchmarks:`
  ([plugins](plugins.md)). They follow the plugin's versions and go with it.

Before loading a public benchmark set, check that its licence allows your
use, and put that licence in `license`. Arena downloads none by itself. A
public set that a model saw in training says little about it: tasks from your
own work say more.
