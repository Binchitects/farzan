# Connecting any MCP client

Core Intel speaks standard MCP. Nothing in the protocol path is specific to one
agent -- `tools/smoke_test.py` and `tools/agent_client_example.py` both use
the vanilla `mcp` SDK, and both work unmodified.

> **Copy-pasteable configs for specific clients live in [`clients/`](../../clients/).**
> That directory says which ones were actually executed and which are
> transcribed from a client's own documentation. This page is the explanation;
> that one is the files.

Two transports, and the choice is about deployment shape rather than features.
The tools, the ACL and the audit log are identical on both.

| | HTTP | stdio |
|---|---|---|
| serves | many developers, one server | one client, one process |
| credential | `Authorization: Bearer <key>` per request | a GitLab token in `CORE_INTEL_TOKEN` |
| identity | resolved per request | resolved once at startup |
| needs | a running server, a port, TLS in production | nothing but the command |

Use **HTTP** for a team: one indexed host, per-request ACL. In the platform the
key is the person's **API key** (the app's **Your account → API key**,
`sk-...`): Core Intel asks the app whose it is and answers as their GitLab account. It
takes no GitLab token there. A standalone Core Intel takes each developer's own
GitLab token instead. Use **stdio** for a single developer on one machine, or
for a client that speaks nothing else.

## stdio

```bash
CORE_INTEL_TOKEN=<your-gitlab-pat> core-intel serve --config /etc/core-intel/config.yaml --stdio
```

The credential is resolved *before* the server starts, so a bad token fails on
stderr where the person configuring the client sees it -- rather than as a tool
error inside an agent transcript, which is where a missing credential is
hardest to recognise for what it is.

`stdout` carries the JSON-RPC stream. Everything Core Intel prints goes to stderr,
so nothing it says can corrupt the protocol.

### Claude Code

```bash
claude mcp add core-intel --env CORE_INTEL_TOKEN=<pat> -- core-intel serve --config /etc/core-intel/config.yaml --stdio
```

### Continue

`~/.continue/config.yaml`:

```yaml
mcpServers:
  - name: core-intel
    command: core-intel
    args: ["serve", "--config", "/etc/core-intel/config.yaml", "--stdio"]
    env:
      CORE_INTEL_TOKEN: <pat>
```

### OpenCode, Cursor, Windsurf, Zed

All take the same three fields under their own key -- `mcp`, `mcpServers` or
`context_servers`:

```json
{
  "command": "core-intel",
  "args": ["serve", "--config", "/etc/core-intel/config.yaml", "--stdio"],
  "env": { "CORE_INTEL_TOKEN": "<pat>" }
}
```

## HTTP

```bash
core-intel serve --config /etc/core-intel/config.yaml --host 0.0.0.0 --port 7700
```

Below, `<key>` is your API key in the platform (keep it in
`LLM_SERVICE_API_KEY`), or your GitLab token for a standalone Core Intel.

### Claude Code

```bash
claude mcp add --transport http core-intel https://core-intel.internal/mcp --header "Authorization: Bearer <key>"
```

### DeepSeek Harness

Executed end to end against a live stack; see
[`clients/deepseek-harness/`](../../clients/deepseek-harness/).

```bash
LLM_SERVICE_API_KEY=<key> NODE_EXTRA_CA_CERTS=deploy/config/traefik/certs/ca.crt \
  dsh --profile headless --patch clients/deepseek-harness/core-intel-mcp.patch.yml \
  "Use the mcp__core-intel__find_symbol tool, with name=DecodeFrame."
```

Core Intel logged `tool=find_symbol user=dev_alpha outcome=ok` — the per-person
identity arriving on the caller's own credential (then a GitLab token, now the
API key), not the shared chat credential.

### Qwen Code

Executed end to end; see [`clients/qwen-code/`](../../clients/qwen-code/).

```bash
qwen mcp add core-intel https://core-intel.internal/mcp -t http \
  -H "Authorization: Bearer <key>" --trust
```

`--trust` is required in a headless run: without it Qwen Code stops for
confirmation before every Core Intel call and nothing proceeds.

### Continue, Cursor, and anything else taking a URL

```json
{
  "url": "https://core-intel.internal/mcp",
  "headers": { "Authorization": "Bearer <key>" }
}
```

Behind a reverse proxy, pass the public hostname or every request is rejected
with 421 by the DNS-rebinding guard:

```bash
core-intel serve --config /etc/core-intel/config.yaml --host 0.0.0.0 --allowed-host core-intel.internal
```

### Locked to a scope

A client may lock its sessions to one of the person's scopes ([scopes](scopes.md)) with one more header beside its key:
`Core-Intel-Scope: product-v3.5` (the scope's key). Every tool then answers only from that scope; `scope_list` and
`scope_current` say which there are and which is in force, and `scope_use` changes it for the session when the person
asks. Code Arena sends it from its `coreIntel.scope` setting (a project's `.code-arena/settings.json`).

```json
{ "mcpServers": { "core-intel": { "url": "https://core-intel.example.com/mcp",
  "headers": { "Authorization": "Bearer sk-...", "Core-Intel-Scope": "product-v3.5" } } } }
```

## Verifying, whichever client

```bash
./arenactl check core-intel --url https://core-intel.internal/mcp --token <key>
```

Seven checks: health, that a bad token is refused, the MCP handshake, the
server instructions, tool registration, a documented fact retrieved from a
pack, and the private index answering with the right repository count.

## What a client has to do to get the benefit

**Pass the server's `instructions` through to the model.** Core Intel returns 1,803
characters at connect time saying that recollection of headers, libraries and
IRQLs is unreliable. Measured: passing it through took tool use from 3 of 20
questions to 8, and accuracy from 12/20 to 14/20. A client that drops it leaves
that on the table -- and dropping it is silent, because everything else still
works.

**Use native function calling**, not a text protocol the model imitates. A text
protocol scored 10/20 and *collapsed to 4/20* when told to check facts first,
because the added prose broke the output format.

Most clients do both by default. Hermes needed patches for the first --
see `tools/hermes-patch/`.
