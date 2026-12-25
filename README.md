<p align="center">
  <img src="docs/assets/hero.svg" alt="Farzan Arena: your team's private AI, on your hardware, that knows your code" width="100%">
</p>

<p align="center">
  <b>The AI platform for teams that can't send their work to someone else's cloud.</b><br>
  A chat that does real work, a coding agent with its own IDE, a studio, meetings and agents,
  running on your GPUs, inside your network, grounded in your own codebase.
</p>

<p align="center">
  <a href="#quick-start">Quick start</a> ·
  <a href="#code-arena">Code Arena</a> ·
  <a href="docs/core-intel/README.md">Core Intel</a> ·
  <a href="docs/README.md">Documentation</a> ·
  <a href="CHANGELOG.md">What's new</a>
</p>

<p align="center">
  <img alt="version" src="https://img.shields.io/badge/version-8.13.1-5b8cff">
  <img alt="self-hosted" src="https://img.shields.io/badge/self--hosted-on%20your%20GPUs-7c4dff">
  <img alt="offline" src="https://img.shields.io/badge/installs-air--gapped-2ea043">
  <img alt="licence" src="https://img.shields.io/badge/licence-AGPL--3.0%20%7C%20commercial-555">
</p>

---

Most teams end up with a chat subscription, a coding assistant, an image tool, a
meeting bot and a few scripts in between. Every one of them is another account,
another bill, and another place your code and conversations go.

**Farzan Arena is all of it in one stack you run yourself.** One sign-in, one set of
permissions, one budget per person, and models you choose, on hardware you own.
Nothing leaves your network, and it installs on a machine that never touches the
internet.

## What's inside

<table>
<tr>
<td width="50%" valign="top">

### 💬 A chat that does the work
Your models, with thinking levels, branches and files. Tools run on the
server: Python in a sandbox, the web you allow, your code through Core Intel. Pages,
diagrams and React components it writes run live beside the answer. Rooms bring
people in, with calls captioned live in each reader's language.

</td>
<td width="50%" valign="top">

### 🧑‍💻 Code Arena
Our own coding agent, with a full IDE in your browser: editor, search, git,
terminals, a debugger and language servers, tabs, breadcrumbs and an Outline
as in VS Code, and a code index that finds code by what it does or by name.
It's one file, installed in one line from your Arena and kept current by it.
Every Arena tool works as you, and every session is synced with the web chat.

</td>
</tr>
<tr>
<td valign="top">

### 🔎 Core Intel, your code's index
It mirrors your GitLab: symbols, references, issues, wikis and **19 documentation
packs** (250,000 pages, 1.8 million searchable passages: ISO standards, the
Common Criteria, the languages and their libraries, advisories, law and more),
whose pages know which pages link to them. A chat can be locked to a scope, so
it answers only from inside one product's code, documents and data. It answers
over MCP, and each developer sees **exactly** what their own GitLab account can
read, enforced in SQL.

</td>
<td valign="top">

### 🧠 Memory that lasts
One memory for the chat and Code Arena. It recalls by meaning, forms memories
from quiet chats, and tidies itself with undo. Chats thousands of messages long
still find what was said at the start, past work is found by what it was about,
and a project keeps its long memory in `.remember/`.

</td>
</tr>
<tr>
<td valign="top">

### 🎨 Studio
Pictures, edits with a brush, video, voices, music, background removal, vector
art with named parts that animate, and 3D models ready to print. They run on the
same GPUs, with the same rights and budgets as the chat.

</td>
<td valign="top">

### 🤖 Agents and apps
Build automations in Agent Studio that run on a schedule, a webhook or GitLab,
follow your skills and remember what they learned, turn a chat
into an app, ask questions of your databases and files, search a wiki of
everything the company knows, make a deck, let a browser agent do a task while
you watch, and sketch a screen that becomes working code. For long work the chat proposes a plan you
approve, and calls its tools from a short program when one call is not enough.

</td>
</tr>
<tr>
<td valign="top">

### 🎙️ Meetings
Record one in the browser or upload it. You get who said what, the minutes, and
action items given to people and reminded on their day.

</td>
<td valign="top">

### 🔬 Science lab
Mathematics, physics, chemistry, statistics, biology and quantum computing,
worked with tools that check each step: SymPy, units, RDKit, Biopython, Lean
with Mathlib for proofs, and Qiskit, Stim, QuTiP, PennyLane and PySCF on
simulators. Each problem is kept as a notebook of its cells, verdicts and
charts.

</td>
</tr>
<tr>
<td valign="top">

### 🔐 Security reviews
A repository read for weaknesses as you: each one quotes its line, names its
CWE and traces the data to it, grounded in CWE, OWASP and CodeQL's guidance,
with scanners beside the model. Its packages are matched against GitHub's
advisories, renewed every day, and **Fix it** writes a test and the fix and
opens the merge request as you.

</td>
<td valign="top">

### 📋 GRC and certifications
Fourteen frameworks with every clause mapped: ISO 27001, 42001 and 22301, SOC
2, PCI DSS, NIST's CSF, 800-53 and 800-171, the AI RMF and the EU AI Act. A
risk register, Statements of Applicability, policies, audits, suppliers and
AI systems, and how ready you are for each certification.

</td>
</tr>
<tr>
<td valign="top">

### 📡 Decision pipelines
Point a pipeline at a huge, live stream of audit, sign-in or forensic logs.
Rules catch what must never be missed, a decision model answers your questions
about every line, and only what it is unsure of waits for you. Teach it from
lines you have labelled, and flagged events start a workflow. Counts and a
written report that cites its events come with it.

</td>
<td valign="top">

### 📈 Measured, and accounted for
Score any model on tasks of your own or on known public sets (HumanEval, MMLU-Pro, GPQA, AIME and more; a
[catalog](docs/benchmark-catalog.md) of 100 benchmarks says which Arena can run), and
read one scorecard of how the company is doing, week by week. Accounts for
people and groups take payments and refunds, keep a ledger, and refuse new
requests when a prepaid balance runs out.

</td>
</tr>
<tr>
<td colspan="2" valign="top">

### 🛡️ Yours to run
SSO, LDAP and two-factor sign-in; API keys of one's own, each with its limits
and budget; groups decide models and tools, and a fair line keeps everyone
moving when it is busy. An audit log nobody changes unseen, a request log
behind its own permission, live checks of every control and the evidence in
one download. A dashboard for each role, llama.cpp, vLLM or SGLang as the
engine, plugins with their own pages and tools that cannot take the rest down,
incremental backups with a maintenance mode, an installer for offline hosts in
one file that installs only the features you choose, and a Helm chart for
Kubernetes that rolls without a gap and grows with its load.

</td>
</tr>
</table>

## Code Arena

```bash
curl -fsSL https://your-arena/api/downloads/code-arena/install.sh | sh
code-arena login --url https://your-arena
cd your-project && code-arena
```

That opens an IDE around the agent in your browser, served from your own
machine. Prefer the terminal? Use `code-arena chat`. Long sessions don't lose
the thread: big results are set aside, older ones are cleared before anything
is summarized, and the agent can read every earlier message back by number.
For long work it plans first: you approve the plan, each step is grounded in
the code and done only once its check passes, a step can be undone, and the
next session carries a half-done plan on. Steps that wait for nothing run at
once, and a short Python program can call its tools many times in one go.
Windows users run `irm https://your-arena/api/downloads/code-arena/install.ps1 | iex`.
[Everything Code Arena does →](docs/code-arena.md)

## By the numbers

Counted or measured on 2026-12-21, on the 8.11.0 tree. Nothing here is a target.

| | |
|---|---|
| **Code** | 181,000 lines of C# (the app and Core Intel), 89,000 of TypeScript (the web app), 49,000 of Python tooling |
| **Tests** | 2,054 server tests, 1,442 web tests and a browser suite on desktop and phone; 76,000 + 27,000 lines of test code |
| **Compliance** | 14 frameworks, 41 controls, each checked live |
| **Knowledge packs** | 19 packs: 250,680 pages, 1,828,081 searchable passages, 921,253 API symbols, 3.5 GB |
| **Links between pages** | The pages that link to an NIST 800-53 control hold 63% of the controls it lists as related; the ten nearest pages by meaning hold 20% ([measured](docs/measurements/pack-links.md)) |
| **Known benchmarks** | 2,480 tasks from HumanEval, MBPP, GSM8K and MMLU; the reference solutions of the 1,910 code and maths tasks pass their own graders |
| **History** | 2,348 commits, 198 database migrations, 140 tagged releases, 109 pages of documentation |

**Pipelines, with the real decision model on generated logs** (10,000 lines each, 50 planted attacks;
[how it was measured](docs/pipelines.md#speed)):

| Log | Rules | Model, new line shapes | Model, shapes it has seen | After teaching it 10,000 labelled lines |
|---|---|---|---|---|
| auditd | 4,200 lines/s | 675 lines/s | 6,200 lines/s | 80 of 80 attacks flagged, 0 false alarms |
| SSH sign-in | 7,300 lines/s | 940 lines/s | 6,300 lines/s | 80 of 80, 0 false alarms |
| Windows security | 7,200 lines/s | 3,500 lines/s | 6,200 lines/s | 80 of 80, 0 false alarms |
| Forensic timeline | 7,200 lines/s | 40 lines/s | 5,300 lines/s | 80 of 80, 0 false alarms |

An untrained model finds only some attacks (0 to 100 of every 100, by log), so write rules for what must never be
missed and teach it. A reviewer's answers alone mostly remove false alarms: they never see the attacks the model passes
with confidence. Truly new line shapes cost about 3.6 a second on 4 CPU cores; the logs are generated, each attack
follows one template, and real logs will do worse.

## How it compares

| | Farzan Arena | Cloud AI assistants | A do-it-yourself stack |
|---|:---:|:---:|:---:|
| Code and conversations stay on your network | ✅ | ❌ | ✅ |
| Knows your codebase, within each person's GitLab rights | ✅ | some, through their cloud | you build it |
| Chat, coding agent, studio, meetings and agents in one sign-in | ✅ | several subscriptions | several projects to glue together |
| A key, a budget and model rights for each person | ✅ | per seat | ❌ |
| Any open model, on your own GPUs | ✅ | ❌ | ✅ |
| Installs on a host with no internet | ✅ | ❌ | rarely |
| Controls and evidence for ISO 27001, SOC 2, HIPAA and the GDPR | ✅ | their own, not yours | you build it |

## Quick start

On a Linux host with Docker (or rootless Podman) and an NVIDIA GPU:

```bash
git clone https://github.com/Binchitects/farzan && cd farzan/deploy
cp .env.example .env      # your domain, the models folder, the first model, six secrets
docker compose up -d
```

Open `https://llm.localhost` and sign in as `admin` with the password from
`.env`. The app fetches its first model and the media models on its own. For an
offline host, one `.run` file carries everything. The
[deployment guide](docs/deployment.md) covers Podman, GPUs across servers and
upgrades. For a large team or for availability, `./arenactl kube install`
checks a cluster first and installs the
[Helm chart](docs/deployment.md#helm). **Core Intel alone**, without the platform, is in
[deploy/core-intel-standalone/](deploy/core-intel-standalone/README.md).

## Models

<!-- models:start -->
These are the models Arena fetches from Hugging Face by itself: the first chat model and the models of the media, speech, knowledge and
decision services you switch on, once at the first start (`DEFAULT_MODELS=download`) or from **Admin → Models → Default models**. Size is
the files it fetches, as Hugging Face lists them; with every service on they come to about 59 GB. Any other repository can be added under **Admin → Models**.

| Model | Hugging Face repository | Task | Size | Licence | Used for |
|---|---|---|---|---|---|
| Qwen3.8-27B (UD-Q4_K_XL quantisation, with its vision projector) | [`unsloth/Qwen3.8-27B-GGUF`](https://huggingface.co/unsloth/Qwen3.8-27B-GGUF) | chat, vision input | 19 GB | apache-2.0 | the first chat model (MODEL in .env) |
| nomic-embed-text v1.5 (f16) | [`nomic-ai/nomic-embed-text-v1.5-GGUF`](https://huggingface.co/nomic-ai/nomic-embed-text-v1.5-GGUF) | text embeddings | 274 MB | apache-2.0 | search and company knowledge (the embed service) |
| bge-reranker-v2-m3 (Q8_0) | [`gpustack/bge-reranker-v2-m3-GGUF`](https://huggingface.co/gpustack/bge-reranker-v2-m3-GGUF) | reranking | 636 MB | apache-2.0 | company knowledge (the rerank service, off until switched on) |
| FLUX.2 klein 4B (Q4_0) | [`leejet/FLUX.2-klein-4B-GGUF`](https://huggingface.co/leejet/FLUX.2-klein-4B-GGUF) | image generation | 2.5 GB | apache-2.0 | the picture server |
| Qwen3-4B (Q4_K_M) | [`unsloth/Qwen3-4B-GGUF`](https://huggingface.co/unsloth/Qwen3-4B-GGUF) | text encoder of the picture model | 2.5 GB | apache-2.0 | the picture server |
| FLUX.2 VAE | [`Comfy-Org/flux2-klein-4B`](https://huggingface.co/Comfy-Org/flux2-klein-4B) | image decoder | 336 MB | apache-2.0 | the picture server |
| Real-ESRGAN x4plus | [`Comfy-Org/Real-ESRGAN_repackaged`](https://huggingface.co/Comfy-Org/Real-ESRGAN_repackaged) | image upscaling | 67 MB | bsd-3-clause | the studio's Enlarge |
| Wan2.2 TI2V 5B (Q4_K_M) | [`unsloth/Wan2.2-TI2V-5B-GGUF`](https://huggingface.co/unsloth/Wan2.2-TI2V-5B-GGUF) | video generation | 3.4 GB | apache-2.0 | the video server |
| UMT5-XXL encoder (Q4_K_M) | [`city96/umt5-xxl-encoder-gguf`](https://huggingface.co/city96/umt5-xxl-encoder-gguf) | text encoder of the video model | 3.7 GB | apache-2.0 | the video server |
| Wan2.2 VAE | [`Comfy-Org/Wan_2.2_ComfyUI_Repackaged`](https://huggingface.co/Comfy-Org/Wan_2.2_ComfyUI_Repackaged) | video decoder | 1.4 GB | apache-2.0 | the video server |
| Whisper large-v3-turbo (CTranslate2) | [`deepdml/faster-whisper-large-v3-turbo-ct2`](https://huggingface.co/deepdml/faster-whisper-large-v3-turbo-ct2) | speech to text | 1.6 GB | mit | the speech server, meetings and calls |
| Kokoro 82M v1.0 (ONNX) | [`speaches-ai/Kokoro-82M-v1.0-ONNX`](https://huggingface.co/speaches-ai/Kokoro-82M-v1.0-ONNX) | text to speech | 354 MB | Apache-2.0 (the original model; this copy states none) | the speech server |
| Piper fa_IR gyro medium | [`speaches-ai/piper-fa_IR-gyro-medium`](https://huggingface.co/speaches-ai/piper-fa_IR-gyro-medium) | text to speech, Persian | 63 MB | not stated | the speech server |
| Laya (English and multilingual checkpoints) | [`convaiinnovations/laya`](https://huggingface.co/convaiinnovations/laya) | decision model: tagging and triage | 1.5 GB | apache-2.0 | the laya module (off by default) |
| BiRefNet lite | [`ZhengPeng7/BiRefNet_lite`](https://huggingface.co/ZhengPeng7/BiRefNet_lite) | background removal | 178 MB | mit | the media studio |
| Chatterbox (English) | [`ResembleAI/chatterbox`](https://huggingface.co/ResembleAI/chatterbox) | voice cloning, text to speech | 3.2 GB | mit | the media studio |
| ACE-Step v1 3.5B | [`ACE-Step/ACE-Step-v1-3.5B`](https://huggingface.co/ACE-Step/ACE-Step-v1-3.5B) | music generation | 8.3 GB | apache-2.0 | the media studio |
| CLIPSeg rd64 refined | [`CIDAS/clipseg-rd64-refined`](https://huggingface.co/CIDAS/clipseg-rd64-refined) | text-prompted segmentation | 605 MB | apache-2.0 | the media studio (traced drawings' parts) |
| TripoSR | [`stabilityai/TripoSR`](https://huggingface.co/stabilityai/TripoSR) | 3D from a picture, quick, in colour | 1.7 GB | mit | the media studio |
| DINO ViT-B/16 (its settings file only) | [`facebook/dino-vitb16`](https://huggingface.co/facebook/dino-vitb16) | image encoder settings for TripoSR | 454 B | apache-2.0 | the media studio |
| TripoSG | [`VAST-AI/TripoSG`](https://huggingface.co/VAST-AI/TripoSG) | 3D from a picture, fine shape | 7.9 GB | mit | the media studio |
| DetailGen3D | [`VAST-AI/DetailGen3D`](https://huggingface.co/VAST-AI/DetailGen3D) | 3D refinement, finer shape | 3.7 GB | mit | the media studio, fetched only when an admin asks * |
| Qwen3.8-Flash-Next (UD-IQ4_XS quantisation, four parts) | [`unsloth/Qwen3.8-Flash-Next-GGUF`](https://huggingface.co/unsloth/Qwen3.8-Flash-Next-GGUF) | chat | 94 GB | qwen-community-1.0 | the standalone Core Intel sample (qwen3.8-flash-next.rtx5090.env) * |
| Qwen3.8-27B (iMatrix NVFP4, MTP layer built in) | [`cdiamond/Qwen3.8-27B-iMatrix-NVFP4-MTP-GGUF`](https://huggingface.co/cdiamond/Qwen3.8-27B-iMatrix-NVFP4-MTP-GGUF) | chat | 17 GB | apache-2.0 | the standalone Core Intel sample (qwen3.8-27b.rtx5090.env) * |

\* Not among the default models: fetched only when an admin asks.

Licences are those on each model's card, read on the date in [`tools/model-catalog.json`](tools/model-catalog.json); check them before you rely on a model, and the card of any model you add. No benchmark scores are listed: Arena has not measured these models for quality. Score yours under **Admin → Benchmarks** ([benchmark catalog](docs/benchmark-catalog.md)). `python3 tools/model-catalog.py` keeps this table, the catalog and the code the same.
<!-- models:end -->

## Under the hood

```mermaid
flowchart LR
  people([People, their tools and Code Arena]) --> traefik[Traefik]
  traefik --> web[Web app] & app[.NET app and API] & core-intel[Core Intel]
  app --> gateway[Model gateway] --> engines[llama.cpp, vLLM or SGLang on your GPUs]
  app --> core-intel --> gitlab[(Your GitLab, read only)]
  app --> tools[Sandboxes, browser, studio servers] & pg[(Postgres)]
```

A .NET 10 app and API with a React web app. Traefik is the only way in: the
pages go to the web app, coding agents' Core Intel to Core Intel, and the API to the
app, an API key's model requests too. The app checks the key, keeps its own
ledger of every model request, and sends the call on to llama.cpp, vLLM or
SGLang on your GPUs, or to another server, itself: the app is the model
gateway. Core Intel mirrors your GitLab with a
read-only token. Prometheus, Loki and Alertmanager watch it all.
[The architecture →](docs/architecture.md)

## Sponsors and thanks

| Sponsor | How they help |
|---|---|
| **[APSoft](https://amnpardaz.com)** (Amnpardaz) | Large-scale deployment and testing |

Thank you also to the authors of the open-source software Farzan Arena is built
on ([the notices](THIRD-PARTY-NOTICES.md)).
[More thanks, and how to contribute or sponsor →](SPONSORS.md)

## Learn more

[Documentation](docs/README.md) · [The chat](docs/chat.md) ·
[Administration](docs/admin.md) · [Deployment](docs/deployment.md) ·
[Core Intel](docs/core-intel/README.md) · [Compliance](docs/compliance/README.md) ·
[Development](docs/development.md) ·
[The plan](docs/plan.md)

**Contributing:** see [CONTRIBUTING.md](CONTRIBUTING.md). **Security reports:** see
[SECURITY.md](SECURITY.md).

**Licence:** dual-licensed, under the **GNU AGPL v3** ([LICENSE.md](LICENSE.md))
or a **commercial license** from Binchitects for uses the AGPL doesn't fit.
[LICENSING.md](LICENSING.md) says which you need. Knowledge packs keep their own
upstream licences.
