# Development

How the repository is laid out, how to build and test each part, and the
conventions that keep it working. Operating a deployment is in the
[README](../README.md) and [admin.md](admin.md); what each test layer proves is
in [testing.md](testing.md).

## Layout

```
LlmService.slnx         every .NET project; Directory.Build.props and global.json beside it
src/
  Llm.Api/              the platform's API: sign-in, OIDC, chat, tools, admin, dashboards (Dockerfile)
  Llm.Core/             its domain and data (EF Core, Postgres)
  Core Intel/                the code index service: indexer, knowledge packs, MCP, CLI (Dockerfile)
  CodeArena/            Code Arena, the coding agent people download: one self-contained file per system
  web/                  the platform's web: React, its own image (nginx)
  core-intel-web/            Core Intel's own web, for Core Intel alone; built into the Core Intel image
tests/
  Llm.Tests/            xUnit; real Postgres and OpenLDAP via Testcontainers (and LiteLLM's schema, for the 7.x import)
  CoreIntel.Tests/          xUnit
  CodeArena.Tests/      xUnit; a fake gateway and fake MCP servers on real sockets
  fixtures/core-intel/       a ctags corpus and documentation fixtures for Core Intel's tests
deploy/                 the platform: docker-compose (and podman.yml), .env.example, config, scripts
  services/             what compose builds or mounts: sandbox, identity proxy, engine router...
  core-intel-standalone/     Core Intel alone: its own compose, config and scripts
tools/                  dn, fetch-sqlite-vec.sh, build-packs.sh, publish-code-arena.sh, offline-nuget/, the test GitLab, Hermes add-ons
arenactl                the one command: doctor, build, code-arena, bundle, install and the rest (docs/scripts.md)
clients/                editor and agent configurations (MCP); the arena CLI and its GitLab CI template
evals/                  evaluation harnesses and their results
docs/                   this documentation; docs/plan.md is the plan and its phases
```

## .NET

The API, Core Intel and Code Arena are one solution, `LlmService.slnx`, on .NET 10. Without the
SDK installed, `tools/dn` runs it in Docker with the repository mounted, and
Testcontainers can reach the databases it starts:

```bash
tools/dn build LlmService.slnx -c Release
tools/dn test tests/Llm.Tests -c Release       # needs Docker (Testcontainers)
tools/dn test tests/CoreIntel.Tests -c Release
```

Code Arena uses the base class library only (no packages). Its standalone
files, one per system, need .NET's runtime packs: `./arenactl code-arena`
builds them into `dist/code-arena/` and packs them for a release
([code-arena.md](code-arena.md)), after building the page of
its IDE from `src/web` (`vite.code-arena.config.ts`, into
`src/CodeArena/web`, which the program embeds): the packs from nuget.org, or
`--offline` from `tools/offline-nuget/`. The page's code is `src/web/src/code-arena/`:
the chat's components, Monaco and xterm.js around Code Arena's API
([its calls](code-arena.md)); its tests run with the web's
(`npx vitest run src/code-arena`). The terminals' tests start a real `/bin/sh`
on a pseudo-terminal, so run Code Arena's tests on Linux or macOS.

Core Intel's tests need Universal Ctags (it decides which symbols exist) and the
pinned sqlite-vec, fetched once and checked against its SHA-256:

```bash
tools/fetch-sqlite-vec.sh linux-x64            # into native/, which the Core Intel project copies
```

Warnings are errors everywhere. The platform's projects add the recommended
analyzers (`AnalysisLevel`); Core Intel runs with invariant globalization.

A new migration for the platform:

```bash
tools/dn tool restore
tools/dn tool run dotnet-ef migrations add <Name> -p src/Llm.Core -s src/Llm.Api -o Data/Migrations
```

Core Intel against a local config:

```bash
CORE_INTEL_ADMIN_EMAIL=you@example.com CORE_INTEL_ADMIN_PASSWORD=a-long-password \
CORE_INTEL_GATEWAY_URL=http://localhost:4000 LITELLM_MASTER_KEY=sk-... \
CORE_INTEL_EMBED_URL=http://localhost:8081 \
  dotnet run --project src/CoreIntel -c Release -- serve --config config.yaml --port 7700
```

## The web apps

Both need Node 26 (the LTS).

```bash
cd src/web
npm ci
npm run typecheck && npm run lint && npm test && npm run build
```

Local UI work on the platform's web is described in
[src/web/README.md](../src/web/README.md). Core Intel's web proxies `/api`, `/admin`
and `/mcp` to a backend on `:7700`:

```bash
cd src/core-intel-web && npm ci && npm run dev      # http://localhost:5173
cd src/core-intel-web && npm test && npm run build  # every route has its help (src/help.ts); typecheck and build
```

## Browser tests

**The platform** (`src/web/e2e`), against a running deployment, on desktop and
phone, in both themes, with axe accessibility checks on every page:

```bash
cd src/web
E2E_PASSWORD=<ADMIN_PASSWORD from deploy/.env> npm run e2e
E2E_CHAT=1 E2E_PASSWORD=... npm run e2e        # adds the chat against the real model
```

`npx playwright install chromium` fetches the test browser; where that is
blocked, `E2E_CHANNEL=chrome` uses the installed Google Chrome. The chat tests
run one after another: every browser signs in as the same admin, and fair use
gives one person one answer at a time.

**Core Intel** (`src/core-intel-web/e2e`): the real backend with fake GitLab (REST and git
over HTTP), LiteLLM and embeddings on real sockets, driving the built app in
Chromium:

```bash
dotnet build src/CoreIntel -c Release
cd src/core-intel-web && npm run build && npx playwright test
```

`CORE_INTEL_BIN` and `CORE_INTEL_WEB_ROOT` point it at another build; screenshots land in
`src/core-intel-web/e2e/.work/screens/`.

## The arena CLI

`clients/arena/arena` and the GitLab CI template ([ci.md](ci.md)) are tested
with Python's own unittest, against a fake gateway and GitLab on a local
socket (the template's tests need PyYAML, and skip without it):

```bash
python3 -m unittest discover clients/arena
```

## The deployment's own tests

Against the running platform, from the repository's root (each described in
[testing.md](testing.md)):

```bash
./arenactl check upgrade --zero --stop-live   # this checkout from zero
./arenactl check functional      # what a person does, as two people
./arenactl check clients         # the API, Core Intel over MCP, Qwen Code, DeepSeek Harness
./arenactl check scale           # many people at once
./arenactl check sandbox         # the sandbox's isolation
./arenactl check dashboards 6h   # every dashboard panel's queries
```

## Images

All three images build from the repository root (the web reads `docs/` for
its manual):

```bash
docker build -f src/Llm.Api/Dockerfile -t llmservice-app .
docker build -f src/CoreIntel/Dockerfile --target server -t core-intel .
docker build -f src/web/Dockerfile -t llmservice-web .
```

The Core Intel image runs its xUnit suite during the build and fails with it; the
runtime image carries the receipt at `/usr/share/core-intel/build-verified`.
`docker compose build` in `deploy/` builds everything the platform runs.

### What a change is in

A change runs once every image that holds it is built again and its service
started again. `tools/images-for.py` reads the Dockerfiles and names them:

```bash
images=$(python3 tools/images-for.py origin/main)    # what changed since origin/main, committed or not
[ -n "$images" ] && (cd deploy && docker compose build $images && docker compose up -d $images)
```

(None named, `docker compose build` would build them all: hence the check.)

## Releasing

A release is a tag, `vX.Y.Z`, on a commit of `main` whose suites all pass.

1. `VERSION` says the release, and `CHANGELOG.md` has its notes: what changed
   for people, what an upgrade does, and anything an admin must do.
2. The first-login tour is this release's: `latestTour` in
   `src/web/src/app/whats-new.tsx` says `release: 'X.Y'` and has a page for each
   thing people will notice (what changed for them, and where to try it; a page
   an admin permission or a feature gates says so). Written with the release,
   not after: a test fails when the tour is older than `VERSION`. Check each
   page's route and permission against `src/web/src/app/nav.ts`.
3. Every suite passes: the .NET tests, both web apps (`tsc`, `oxlint`,
   `vitest`), the deployment tooling (`python3 -m unittest discover -s
   tests/deploy`), and the outside-in suites against the stack running this
   commit ([testing.md](testing.md)).
4. The compliance checks pass against the stack running this commit:
   `./arenactl check compliance` exits 0
   ([compliance](compliance/README.md#checking-a-live-stack)). A change that
   makes a control weaker is under **Weakened controls** in the changelog.
   The release scan passes: `python3 tools/release-scan.py` writes the SBOM
   and exits 0 ([supply chain](compliance/README.md#supply-chain)).
   The licence check passes after a restore: `./tools/dn restore src/Llm.Api`,
   `./tools/dn restore src/CoreIntel`, then `python3 tools/licence-check.py
   --nuget` exits 0 (every source file's SPDX and copyright lines, every
   package's licence against `docs/compliance/licence-policy.yaml`,
   THIRD-PARTY-NOTICES.md current, the licence labels, and every commit by the
   copyright holders or signed off). A new dependency: `python3
   tools/licence-check.py --write` lists it ([LICENSING.md](../LICENSING.md)).
5. An upgrade from the oldest release the bundle takes (5.2.0) keeps every
   person, chat and setting: `./arenactl check upgrade --from v5.2.0
   --stop-live`. Each migration applies on that release's schema.
6. The images: `./arenactl build --all` (every feature's, built and pulled).
7. Code Arena: `tools/fetch-code-arena-packs.sh` before the images (the app
   image carries its builds); its packages for the release
   (`./arenactl code-arena`, into `dist/`) are made by the installer's
   step below when `dist/` has none.
8. The offline installer: `./arenactl bundle --no-build` (the images of step 5;
   `--with-deps` for the host's dependencies, `--models` and `--packs` for a
   bundle that carries them) writes
   `dist/arena-VERSION-offline.run` and its `.sha256`. It needs the tags
   of the releases since 5.2.0 (`git fetch --tags`) and the embedding model in
   `MODELS_DIR` (it says so when either is missing). Check it:
   `sh dist/arena-VERSION-offline.run verify`, and
   `sh dist/arena-VERSION-offline.run upgrade --dir DIR --dry-run` against
   an installation of the oldest release it upgrades.
9. Tag the commit and push the tag, make the GitHub release (`gh release
   create vX.Y.Z --title "Farzan Arena X.Y.Z" --notes-file NOTES --latest`),
   and attach the SBOM (`dist/arena-VERSION.cdx.json` and its `.sha256`).
   The `.run` is too big for a release's assets: it is handed over as a file.
10. The images on GitHub Packages: `./arenactl publish --release` pushes
   every image the stack builds, by service, to
   `ghcr.io/binchitects/farzan/SERVICE:VERSION` (and `:latest` for a final
   release; a pre-release never moves it). The images are the bundle's own,
   `arena-SERVICE:VERSION` as step 7 tagged them. It writes their digests to
   `dist/arena-VERSION-images.txt`, attaches that to the release and lists
   the images in its notes. Each image goes as the engine saves it, so its
   digest on the registry is the one it has here and in the bundle. It is sent
   by arenactl itself, in chunks of 4 MiB one after another, not by the
   engine's push: over a slow link the engine sends every layer at once and
   times out. A chunk the network breaks is sent again (`--retries`), a layer
   the registry has is skipped, and a run that stops goes on from there when
   run again. It needs a token that may write packages: `gh auth refresh -s
   write:packages` (it asks `gh auth token` for it), or `ARENA_REGISTRY_TOKEN`;
   the token is never printed. Each image is saved first, in
   `ARENA_PUBLISH_TMP` or `--work-dir` (vLLM's needs about 40 GB). A new
   package starts private: make it public once, in its settings on GitHub.

A migration that rewrites or indexes a big table (an `AddColumn` with a stored generated column, a new index on a
big table) takes as long as the disk needs to write it again, minutes to hours on a big database. The command
timeout of the migration is none (`StartupDatabase`, `Database:MigrationTimeoutMinutes` sets one), and the installer
watches the database instead. Add the release and the tables to `deploy/migration-weight` (`SINCE | tables`) so the
installer measures them before it stops anything, estimates the time and the disk, and refuses when the disk is too
small. A migration is one transaction (never `suppressTransaction`): a failed or cut-off one rolls back whole, and the
installer's rollback relies on that (no migration committed means nothing to restore). The upgrade's tests with a big
database are `test_installer.py` (the fake Postgres in `fake_engine.py`, `FAKE_DB`).

When a release can no longer upgrade from 5.2.0 (a migration or a file that
needs a release in between), raise `UPGRADES_FROM` in
`deploy/scripts/make-installer.sh`: the installer then refuses anything older
and says which release to upgrade to first.

## CI

`.github/workflows/ci.yml` runs on every push: the API, Core Intel and Code Arena tests (and Code Arena's Linux package), both web
apps, each in a browser (the platform's images behind Traefik with no model,
Core Intel with its fakes), the deployment tooling's tests, and every env sample
resolving into a complete compose file. Nothing publishes from CI: the release's images are
pushed by `./arenactl publish` (step 9 above), the same images the bundle carries.

## Conventions

- **Commits** say what changed and why, in plain words; one concern per commit.
- **Secrets never enter the repository.** `.env` holds them, and `.env.example`
  only says how to make each one (`openssl rand -hex 32`). Nothing prints them.
- **No Docker socket in a web container.** The app changes what runs through
  the engines' own APIs and control files the servers read, never Docker.
- **Core Intel's tool names, descriptions and schemas** (`src/CoreIntel/Server/ToolCatalog.cs`)
  are text a model reads on every request; change them deliberately.
- **Core Intel's tool results** are written byte for byte in a fixed shape
  (`Util/PyJson.cs`, `Util/PyStr.cs`): a model reads them, and a changed byte is
  a changed prompt.
- **Changing what ctags extracts** means bumping `Ctags.SymbolContractVersion`,
  so existing indexes re-extract.
- The outside-in suites in `deploy/scripts/` keep passing in every change: they
  are how a deployment is judged, not the unit tests.

## New models: which engines can run them

Once a week (and after an engine upgrade) run `tools/model-support.py`: it reads the architecture of the main publishers'
newest open models from Hugging Face and asks this host's vLLM, SGLang and llama.cpp images whether they know it. A model
no engine knows is named and the exit code is 1: look for an engine release (or the engine's own build for that model),
upgrade, and run it again. `--models ORG/NAME` checks a model by name; `HTTPS_PROXY` and `HF_TOKEN` are honoured.
