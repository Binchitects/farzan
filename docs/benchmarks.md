# Model benchmarks

A benchmark is a set of tasks, each with a rule for grading the answer. Run
it on your models to see what each gets right, how fast, and at what cost.
Admins use it to choose a model, to check one after a change, and to watch it
over time. It needs the right to manage models.

It is not the quick test under **Admin → Models → Test**, which is a fixed
check of one model's abilities and capacity.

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

Each converter reads the file the source gives (JSON, JSONL, CSV, TSV or, with `pyarrow`, Parquet), or a folder of them. MMLU's
source is `data.tar` (about 170 MB, unpack `data/test/`; people.eecs.berkeley.edu/~hendrycks/data.tar). The other sets are
under 10 MB each.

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
