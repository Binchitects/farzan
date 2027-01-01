# Arena MCP

Every tool a person has in the chat, for their own agent: one MCP server at
`https://DOMAIN/mcp`, signed in with **their API key**. Code Arena, Claude
Code, Qwen Code, Continue or any MCP client connects once and gets Core Intel, the
web, Python, pictures and the servers, APIs and plugins the admins added, with
the same names and schemas as in the chat, run as that person.

## Connecting

**Connect your tools** (`/setup`) has the address, the tools it serves you,
and setups to paste. Keep the key in `LLM_SERVICE_API_KEY`, not in a file you
share.

```bash
# Claude Code
claude mcp add --transport http arena https://DOMAIN/mcp \
  --header "Authorization: Bearer $LLM_SERVICE_API_KEY"

# Qwen Code (no --trust: a tool that asks first should ask you)
qwen mcp add arena https://DOMAIN/mcp -t http \
  -H "Authorization: Bearer $LLM_SERVICE_API_KEY"
```

Other clients (streamable HTTP):

```json
{ "mcpServers": { "arena": { "type": "http", "url": "https://DOMAIN/mcp",
  "headers": { "Authorization": "Bearer <your API key>" } } } }
```

- The key is the one **Your account → API key** makes (`sk-…`), the same that
  calls the gateway. A new key replaces the old one here too.
- With the stack's own CA, Node-based clients need
  `NODE_EXTRA_CA_CERTS=deploy/config/traefik/certs/ca.crt` (see
  [clients/README.md](../clients/README.md)).
- `GET https://DOMAIN/.well-known/mcp` says where the server is and how to sign
  in, for clients that look (`url`, and `codeUrl` for the tools as code).

## Tools as code

At `https://DOMAIN/mcp/code` the same tools are served as code: in place of
every definition, two tools.

- **`search_tools`** (`query`, `most`, 8 unless said, up to 30) finds the
  functions a program may call by what they do: each as Python calls it
  (`arena.core-intel.find_symbol`), with its description and its parameters.
  Without words, the whole list, a line each.
- **`run_code`** (`code`) runs a Python program in Arena's sandbox, as the
  chat's **Tools as code** does ([chat.md](chat.md)): `import arena`, then
  `arena.core-intel.find_symbol(name="DecodeFrame")`. Each call goes to Arena MCP
  as a call of the agent's own would: as the person, audited (`mcp.call`, the
  program as `code` and each call it made), counted against their requests a
  minute. Only what it prints comes back; at most 100 calls a program.
- **Listed as they are**: the tools that ask first (the agent asks the person
  before each, as at `/mcp`), and those a program cannot call: Python, vector,
  deep research and the admins' sandboxed servers.

The agent chooses by its address: **Connect your tools** has a switch, **Tools
as code**, that puts `/mcp/code` in the setups (one key can serve two agents,
each its own way). It is there while the person may use **Calling tools from code**
(Admin → Tools, with the sandbox); without it, `/mcp/code` lists every tool, and
the notes for the agent say why. Code suits strong models and many tools (two
short definitions read, one program for many calls); small models do better
with the tools direct at `/mcp`.

## What it serves

- **Exactly the person's chat tools**: those on, allowed to them (Admin →
  Tools: everyone, admins, or groups) and available now. A tool off in new
  chats is still theirs, so it is served. There is no separate switch per tool:
  taking a tool away in Admin → Tools takes it away here at once.
- **The same functions**: Core Intel's (`find_symbol`, …), `run_python`, `web_search`,
  `fetch_page`, `generate_image`, `generate_video`, `speak`, `calculate`,
  `current_time`, `days_between`, `decide` (Laya, while its module runs:
  [chat.md](chat.md#decide-laya)), `deep_research` (below), and
  `server__function` for each MCP server, API and plugin (`pets__list_pets`).
- **Deep research** (`deep_research`, a `question`), for whoever may use it
  (Admin → Tools → Deep research). It runs as in the chat, in a new chat of
  the person's own titled "Deep research: …": in turn, with their default
  model, tools and credit, its parts by sub-agents. It is checked as a message
  sent with **Deep research** on (the safeguards, the deep research a day).
  The agent hears the step as progress (waiting in line, planning the
  research, its parts, a call waiting for the person, writing the report),
  then gets the report with the chat's address, where the person reads its
  parts. Cancelling the call stops it; the chat keeps what was done. It takes
  minutes: give the client a long tool timeout. While **Web** asks before each
  call, it is not served (nobody is in its chat to allow the web's calls), and
  the notes for the agent say so, as does **Connect your tools** (it is not
  listed among the tools served); the person starts it in the chat instead.
- **The person's files with the key**: besides `/mcp` and Code Arena's
  `/api/code-arena`, the key reaches the chat's file routes alone
  (`POST /api/chat/attachments`, `GET /api/chat/attachments/{id}/content` and
  its `pages`), for Code Arena's IDE, which relays them; a file is the
  person's own, or one shared with them, or not found. Every other route of
  the chat takes the sign-in alone.
- **Each function says whose it is**: `_meta` `arena/tool` names the chat's
  tool it is a function of (`core-intel`, `python`, `web`...), so a client can group
  them as the chat's **Tools** menu does (Code Arena's menu and its tools on
  demand do).
- **Not served**: the chat's own tools. Reading files (a chat's files),
  questions to the person (`ask_user`), sub-agents (`delegate`) and the canvas
  (`canvas_*`, a document kept beside a chat) have no chat here.
- **A tool that asks first** (Admin → Tools, or a plugin's writes) cannot show
  the app's **Allow** card here. It is served with `destructiveHint: true`, and
  its description tells the client to ask before each call. Let the client ask:
  do not trust every tool (`--trust`, yolo modes).
- **Notes for the agent** come with `initialize`: who the tools run as, each
  tool's own instructions (Core Intel's among them), and the tools that are not
  available now with the reason (a plugin whose account the person has not
  connected yet, a server that is down or too slow to answer).
- **Files a tool makes** (a picture, a sound, Python's output) come back as a
  link to `https://DOMAIN/api/chat/attachments/{id}/content`
  (`resource_link`), and pictures and sound up to 4 MB inline as well.
  `resources/read` reads a link with the key; the person opens it in the
  browser, signed in. A client of 2025-03-26 or older gets the links in the
  text. The files are kept with the person's files, outside any chat.
- **Prompts**: the person's skills as they see them in the chat's `/` menu:
  their own, their groups', the company's and their plugins'. Each parameter
  is an argument; `prompts/get` returns the instructions filled in, as one
  user message. A name in two places is theirs first, as in the menu.

## The internal tools, by name

Every internal tool of the chat is served here as the person, by the tool's own `arena/tool` id, so Code Arena and other
agents get them by default (Code Arena reads where Arena MCP is, and which tools it serves the person, in `mcp` of
`GET /api/code-arena/config`: `enabled`, `url`, `codeUrl`, `transport`, `protocolVersions`, and `tools` as
`{id, title, description, askFirst}`; the functions and their JSON schemas are `tools/list`'s). A tool is served only while the
person may use it (Admin → Tools, and the feature it needs under Admin → Access), its module runs and, for pictures,
video and speech, they have credit left.

| Tool (`arena/tool`) | Functions | Needs |
|---|---|---|
| `image` | `generate_image` | Pictures; picture credit |
| `studio` | `studio_start` (`action`: make, edit, vary, enlarge, move, cutout, speak, music, draw, trace, reshape, animate, export, model3d, refine3d, with `prompt`, `source_id`, and for painting over `picture` and `mask`), `studio_job` (waits up to 60 s), `studio_gallery` | Pictures (speech and music: Speech; 3D: 3D; video: Video) |
| `vector` | `draw_svg`, `animate_svg` | Pictures |
| `video` | `generate_video` | Video; video credit |
| `speech` | `speak` | Speech; speech credit |
| `model3d` | `make_3d_model` | 3D |
| `3d` | `make_3d_parts`, `make_texture`, `make_3d` | 3D |
| `web`, `research` | `web_search`, `fetch_page`, `deep_research` | Web search, Research |
| `core-intel` | `find_symbol`, `find_api`, `search`, `read`, `repo_search`, `repo_refs`, … | Code read |
| `knowledge`, `data` | knowledge search, `data_tables`, `data_query` | Knowledge, Data |
| `python`, `code` | `run_python`, `run_code`, `run_tests` | Python |
| `lab`, `chemistry`, `biology`, `quantum`, `proofs` | `math_*`, `chem_*`, `bio_*`, `quantum_*`, `qec_sample`, `qubit_dynamics` | Python |
| `browser` | `browser_open`, `browser_read`, `browser_click`, `browser_type`, … | Browser |
| `plans`, `reviews` | `plan_make`, `plan_show`, `plan_change`, `review_branch`, `review_get`, `review_merge_request` | Plans, Review |
| `memory`, `decisions`, `experts`, `incidents`, `skills`, `laya` | the person's own memory, decisions, experts, incidents, skills, `decide` | Memory, Wiki |
| `benchmarks` | `benchmark_list`, `benchmark_scores` (read only) | Manage models |
| `calculator`, `time` | `calculate`, `units_convert`, `current_time`, `days_between` | none |

**The studio** works on the person's gallery: `studio_start` begins a job as Studio's page does (the same checks: what they may
do, what runs here, at most three going) and answers its `job_id`; `studio_job` follows it and, when it is done, brings the
files as any tool does. A painted change sends `picture` and `mask` as PNG data URLs the same size (a multiple of 16, at most
1024 a side). The VM of Code Arena is Code Arena's own, on the person's machine, and is not an Arena tool.

**Limits and audit are the person's**: each call is audited (`mcp.call`, tool and function) at the time it started, a call of a
tool that reaches a model (`image`, `studio`, `speech`, `video`, `research`) counts as one request of theirs in the minute
(**Settings → Rate limits**; refused calls are audited `mcp.rate_limited`), and what costs is paid from their credit.

## Who it runs as

- The key is checked at the gateway by its SHA-256: the key itself never leaves
  the app. The answer is kept for 30 seconds, so a replaced, deleted or blocked
  key stops working within that. A disabled person is refused on their next
  request.
- Core Intel answers as the person (the chat's token and their email): no GitLab
  token is needed here. A plugin calls its service with the person's own
  account. Pictures and speech go through the gateway on the person's credit;
  while they have none of a kind left (or none given: "You have no picture
  credit: an admin sets it under People"), `generate_image`, `generate_video`
  or `speak` is left out of `tools/list` and the notes say why, so the agent
  does not offer it (a call by its name hears the same);
  pictures and video count against their pictures a day (Settings →
  Safeguards). Pictures, speech, video and each deep research started count
  against their key's requests a minute too, when an admin sets one, as one
  request in the minute the call started however long it runs: past it the
  call is an error saying so, audited as `mcp.rate_limited`. The requests a
  deep research run makes are its chat's, held by the deep research a day and
  the fair line, not by the key's limits
  ([admin.md](admin.md#rate-limits-for-api-keys)).
- **Every call is audited**: `mcp.call`, with the tool (a built-in's id, or the
  plugin's or server's name), the function, and whether it worked, entered when
  it ends at the time it started. A call the client stops is audited too.
- **Refused**: 401 with no key, a key the gateway does not know, a blocked key,
  or a disabled person (the body says which); 503 when the gateway cannot be
  asked; 404 when Arena MCP is off.

## The protocol

- Streamable HTTP, protocol **2026-07-28** (the revision that drops the
  handshake and sessions), beside the legacy 2025-11-25, 2025-06-18, 2025-03-26
  and 2024-11-05 for clients that still open with `initialize` (Code Arena,
  Claude Code and Qwen Code do today). Served: `server/discover`, `initialize`
  (legacy), `ping` (legacy), `tools/list`, `tools/call`, `prompts/list`,
  `prompts/get`, `resources/list`, `resources/templates/list`, `resources/read`.
- **The 2026-07-28 revision**: a request carrying
  `_meta["io.modelcontextprotocol/protocolVersion"]` is served statelessly. Its
  `MCP-Protocol-Version`, `Mcp-Method` and `Mcp-Name` headers (the name
  `=?base64?…?=` when not plain ASCII) must match the body: otherwise 400 and
  HeaderMismatch (-32020); a version not served is 400 and
  UnsupportedProtocolVersion (-32022) with `supported` and `requested`; a method
  not served is 404 (-32601). Every result has `resultType: "complete"` and the
  server's identity in `_meta["io.modelcontextprotocol/serverInfo"]`; the lists,
  `server/discover` and `resources/read` say `ttlMs` (a minute) and
  `cacheScope: "private"`; tools come in a fixed order (by name); a file not
  found is -32602. No `Mcp-Session-Id` is given; a closed response stream
  cancels a call. `initialize` agrees only on a legacy revision (an unknown one:
  2025-11-25).
- **Arena as a client** (the MCP servers and APIs admins add, plugins, Core
  Intel): it asks `server/discover` first, as the revision asks; a server that
  lists 2026-07-28 is spoken to so (each request's `_meta` and headers, tools'
  `x-mcp-header` parameters mirrored as `Mcp-Param-*`, a tool marked wrongly left
  out of the list); any other answer (a legacy server's 400, 404 or 405, or
  silence for 15 seconds) falls back to `initialize` with 2025-11-25. A result
  that asks for input (`resultType: "input_required"`: elicitation, sampling or
  roots) fails the call with why: Arena gives its tools none.
- **Core Intel's MCP** (the official C# SDK) serves both eras the same way. A
  `scope_use` lock is kept on the legacy session, or, with the stateless
  revision, on the key or token the client signs in with (every connection made
  with it); the `Core-Intel-Scope` header works for both.
- Requests are `POST /mcp`. `GET` and `DELETE` answer 405: the server sends
  nothing unasked, and there are no sessions to end. It is stateless: each
  request carries the key, a person's tool list is kept a minute, and the
  `Mcp-Session-Id` it gives is only a label.
- **Connecting never waits long for a tool server.** `initialize` and
  `tools/list` start the person's tools; those that are a network round trip
  (Core Intel, an admin's MCP server, a plugin) start together, beside the others,
  and are waited for 10 seconds at most (`Mcp:ListWaitSeconds`), all together.
  A plugin with a sign-in of each person's own has it read first (and renewed
  if it lapsed) within the same wait, then connects beside the rest. One slower is listed as not available now, with
  that reason, and the list is then kept 10 seconds instead of a minute, so
  the next list asks it again. Before 5.3 they started one after another and
  each could hold the connection for a minute: a slow Core Intel made Claude Code
  (30 s), Qwen Code and Code Arena give up on Arena MCP.
- `tools/call` answers as server-sent events when the client accepts them: the
  tool's progress as it comes (when the client sent a `progressToken`; Core Intel
  and MCP servers report it), a comment line every 15 seconds while it runs
  (so a proxy does not drop it), then the answer. `notifications/cancelled`
  stops a call; so does the client hanging up.
- A tool's failure is a result with `isError`, as in the chat. An unknown
  function, or one the person may not use, is a JSON-RPC error (-32602).

## Settings

**Settings → Arena MCP → Arena MCP** (`Mcp:Enabled`, on by default, applies
at once). Off, `/mcp` and `/.well-known/mcp` answer 404 and Connect your tools
leaves it out. **Wait for a slow tool server** (`Mcp:ListWaitSeconds`, 10
seconds, applies at once) is how long connecting waits for Core Intel, the MCP
servers and the plugins (above).

Traefik sends `/mcp` and `/mcp/code` on `DOMAIN` to the app, beside `/api`,
`/connect` and `/.well-known` (`deploy/config/traefik/routes.yml`).

## How it is tested

`tests/Llm.Tests/ArenaMcpTests.cs` connects with the app's own MCP client and
with plain requests: initialize, list and call with a person's key, each call
audited; no key, a wrong key, a blocked key and a disabled person refused, the
gateway asked once for a while; a group's tool served only to its members, and
a tool that asks first marked; an Core Intel call made as the person (their email at
Core Intel); an admin's MCP server proxied with its progress; a call cancelled; a
picture inline and as a link that `resources/read` reads and the person opens;
a server that never answers listed as not available within the wait, and
asked again on the next list, a plugin with a person's own sign-in too; at
`/mcp/code`, `search_tools` and `run_code` with the tools that ask first listed
as they are, a search finding a function with its parameters, a program's calls
made as the person and audited, and without Tools as code every tool listed.
`tests/Llm.Tests/DeepResearchTests.cs` runs `deep_research` for an agent: a
chat of the person's own does it, its steps come as progress and the report as
the result; not served, saying why (in the agent's notes and on Connect your
tools), while the web asks first, when an unknown function name is still "no
tool named"; gone when the person may not use it.
`src/web/src/pages/setup.test.tsx` checks the setups on Connect your tools.
