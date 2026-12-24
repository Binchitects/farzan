# NVIDIA NOCA: review for 8.12 (2026-12-20)

Research from NVIDIA's repository, docs and whitepaper, open model cards and our
own code. Nothing was cloned, installed or run. Everything below marked
"reported" is a user report that we did not reproduce.

## Verdict

**Do not add NOCA as a product component in 8.12. Take its safety design into
our own browser agent, and run one trial before deciding on desktop control.**

- It matches the goal (agents that operate computers, with checks outside the
  model), and its five controls are good.
- It is a research preview (v0.0.1, 2026-12-16), takes no outside pull requests,
  and offers best-effort support only.
- Its managed sandbox is reported broken on Linux and WSL2
  ([issue 68](https://github.com/NVIDIA/NOCA/issues/68): open on
  2026-12-20, two users confirm it, no maintainer reply, no newer release; one
  user reports a source fix).
- It documents no air-gapped install. We ship an offline installer.
- NVIDIA's own notices say redistribution review is not finished.
- It needs a Docker socket, one desktop per agent, and has no web UI, users or
  roles.
- No result exists with any open-weight model.

## What it is

NVIDIA-Labs Open Computer Agent. A model proposes actions; a runtime outside the
model decides what happens. It operates another machine's desktop, browser and
terminal.

| Part | What it does |
|---|---|
| `noca` CLI (Go) | Runs on the host; keeps model keys and SSH logins |
| Agent (Python, Pydantic AI) | Runs in an NVIDIA OpenShell sandbox |
| Controllers (FastAPI) | Run on the controlled machine: computer, browser, terminal |
| Modes | Native (its own planner), Codex, Lite (an outside program picks actions) |

### The five controls

1. Credentials stay outside the sandbox, and the sandbox's network is limited.
   The controlled machine's own network is **not** limited, and the agent has
   the target account's full permissions. This is weaker than our browser
   proxy.
2. A desktop action is refused if the screen state it was based on is over 30 s
   old or focus or geometry changed. It does not detect every screen change, and
   browser element actions have no such check.
3. An action with unknown outcome is not repeated blindly.
4. A human approval is tied to the exact call that was reviewed.
5. "Done" must cite recorded evidence.

Approvals, the evidence gate and reconciliation work only in Native mode. NVIDIA
states that approvals are oversight and not a security boundary, that prompt
injection resistance is not measured, and that evidence is checked for
eligibility and not relevance.

## Systems

| | Support |
|---|---|
| Host | Linux amd64/arm64, Apple-silicon macOS, Windows only through WSL2 |
| Controlled machine | Linux (X11, no Wayland), Windows amd64, macOS arm64; unlocked desktop session needed |
| VM | Not required. An existing machine over SSH, the host itself, or a Multipass VM (Ubuntu 24.04, 6 CPU, 8 GB, 40 GB) |
| Docker | Required for the managed sandbox (Docker 28+, Linux 6.2+). Controllers and agent can run without it, with less protection (documented, not tested) |
| GPU | None for NOCA. The model server needs it |
| Airgapped | Mirrors exist, no offline procedure |

## Does it fit Arena

Already there: the browser agent (v6.3) with take-over and ask-first, screen
sharing, the sandbox, approvals, safeguard detectors and an audit hash chain.
So NOCA's new ability for us is **desktop and whole-machine control**, not
browsing.

The sandbox (NVIDIA OpenShell, Apache 2.0, donated to the CNCF) is pinned at
v0.1.4. It needs no privileged container, and supports Docker, Podman,
Kubernetes and a MicroVM, but NOCA documents only Docker. Newer OpenShell
(0.1.13) has changed how Linux installs are packaged, so an upgrade is not free.
OpenShell telemetry is on by default.

Conflicts:

- NOCA's gateway needs a Docker socket. It is a host service, not a web app, so
  whether our rule forbids it is your decision. Podman support in NOCA is not
  stated.
- Starting a desktop per session from Arena needs socket or cluster access,
  which our web app does not have.
- Our browser approval logic reads the DOM. It does not work for pixel clicks.
- Our safeguards read text. They do not see clicks or what a screenshot says.
- Our browser proxy blocks internal addresses. Operating internal apps would
  weaken that control.
- Windows desktop control does not fit the Linux compose stack.
- Using NOCA's controllers or Lite mode directly loses its approvals and
  evidence gate, so we would build our own.

A gap found on the way: the browser agent's actions are not in the audit chain.
The chain records a take-over (`BrowserEndpoints.cs:68`) and plugin calls, not
the clicks and typing.

## Models we can host

Vendor-published scores, in vendor harnesses, none inside NOCA.

| Model | OSWorld-Verified | OSWorld 2.0 | Licence | Fit on H200 |
|---|---|---|---|---|
| Qwen3.8-27B | 84.3 | 19.4 full / 48.0 partial | Apache 2.0 | one GPU |
| Nemotron 3.5 Super VL | 52.3 | not stated | OpenMDW-1.1 | one GPU |
| Holo4-27B | 85.2 (version not stated) | 61.7 | non-commercial | one GPU |

The cards' "OSWorld-Verified" and "2.0" are not shown to be comparable with
NOCA's "1.0" and "2.1", so do not compare 84.3 with 88.1.

Short desktop tasks look workable with Qwen3.8-27B; long ones still mostly fail.
NOCA's headline 88.1% on OSWorld 1.0 used Claude Opus 5.5, a cloud model, and
is 44.4% on OSWorld 2.1.

Open local-model problems (reported):
[issue 66](https://github.com/NVIDIA/NOCA/issues/66), a forced tool call hangs
on local vision servers;
[issue 67](https://github.com/NVIDIA/NOCA/issues/67), coordinate scale of
Qwen-VL and Gemma.

## Cost

- Licence: none. Apache 2.0, with GPL and LGPL parts.
- Per running agent: one desktop, by default 6 vCPU, 8 GB RAM, 40 GB disk.
- Tokens per task (estimate): short task about 0.1M new input and 4K output;
  long task about 1M new input and 30–70K output.
- GPU (estimate, low confidence): 15–25 active agents per H200 with
  Qwen3.8-27B, at one step every 10 seconds with prefix caching.
- This machine has one RTX 3090 (24 GB, 23 GB in use) and 174 GB free disk.
  Qwen3.8-27B has run here as a Q4 build (its prompt cache is on disk). Whether
  that build takes screenshots and forced tool calls is not checked. A small
  trial may fit; many agents will not.
- Not measured by anyone: NOCA's time, token overhead and money per task.

## Options for 8.12

| Option | Work | Gives | Needs |
|---|---|---|---|
| A. Harden our browser agent with the controls (recommended) | Small to medium | Bound approvals, stale-page refusal, no blind replay, evidence for "done", full audit of actions | Nothing new |
| B. Trial NOCA on a spare Linux or Windows machine (with A) | Small | Real numbers with our models; a yes or no on desktop control | Your yes for downloads; a GPU for the model (perhaps this one) |
| C. Desktop control using NOCA's controllers behind our own approvals and audit | Large | Windows, Linux and macOS desktops | B first; redistribution cleared by NVIDIA |
| D. Ship NOCA whole | Large | NOCA as is | Not advised now |

## Code Arena

It fits better than the server, but not as a drop-in. Read at HEAD `b77abbab`
(2.0.0).

Code Arena already has 21 browser tools and seven VM tools (list, power,
snapshot, screenshot, run, copy, test) for VirtualBox, VMware, libvirt and
Hyper-V (no screenshot on Hyper-V). It has no VM input and no desktop control.

What it needs first:

1. **Tool results that carry images.** Today the model cannot see any screenshot
   a tool takes; it only gets a file path. This blocks computer use by any route,
   and it limits the browser and VM tools now.
2. **Approvals bound to the exact call.** "Always" covers a tool name, so it
   would cover any click.
3. Its own evidence check and a record of actions.

Routes into NOCA:

| Route | Verdict |
|---|---|
| Controllers over HTTPS, called by Code Arena's own tool | Best: native Windows, no Docker, no CLI. Keeps only part of controls 2 and 3 |
| MCP wrapper around the controllers | Model would be blind until item 1; no bound approval |
| Lite mode through the `noca` CLI | Needs Docker, no native Windows; linking is blocked on Linux operators |
| Codex mode | Runs Codex inside NOCA; not a way to drive it |

Also: the controllers listen on all interfaces by default, the browser and
terminal token grants the whole service, and redistribution is not cleared, so
Code Arena should not bundle them yet.

Look again when: issue 68 is fixed, an offline install is documented,
redistribution is cleared, and a release after v0.0.1 exists.

Nobody has reproduced NVIDIA's benchmarks or audited its security yet, as far as
we found.

## Sources

- https://github.com/NVIDIA/NOCA (README, docs, whitepaper preview, issues)
- https://docs.nvidia.com/noca/latest/docs
- https://research.nvidia.com/ai-security/five-controls-help-keep-computer-use-agents-within-scope
- https://docs.nvidia.com/openshell/v0.1.4/about/support-matrix.md
- https://huggingface.co/Qwen/Qwen3.8-27B
