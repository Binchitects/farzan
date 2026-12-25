# Code Arena

Code Arena, Farzan Arena's own coding agent, is its own project:
**github.com/Binchitects/code-arena**, in Rust, for Linux, macOS and Windows,
working with every Arena from 8.0 on. Its manual, its releases and how to build
it are there. This page says what this Arena serves it. (Until 8.2, a C# Code
Arena, its IDE in the browser and Code's workspaces on the server were part of
this repository; they left it with 8.2.)

## Getting it

From this Arena, when an administrator has published a version (**Your account →
Connect your tools** lists the packages), else from its releases. Unpack it, put
`code-arena` on your PATH, and sign in:

```bash
code-arena login --url https://DOMAIN              # asks for your API key
code-arena login --url https://DOMAIN --ca ca.crt  # the Arena's certificate from the company's own CA
code-arena doctor                                  # what this Arena offers it, feature by feature
```

It talks only to this Arena, with the person's API key: the model through the
gateway, and Arena's tools as the person. `feature.code_arena` (Admin → Access)
says who may use it.

## The update server

This Arena can serve Code Arena's builds itself, so that computers update without
reaching GitHub.

1. **Admin → Code Arena → Add packages**: the packages of a release, as published
   (`code-arena-VERSION-SYSTEM.tar.gz`, `.zip` for Windows), one per system your
   people use. Check them against the release's `SHA256SUMS`; the page shows each
   package's SHA-256.
2. **Publish** the version.

Code Arena's IDE, signed in to this Arena, asks at start and once a day
(`GET /api/downloads/code-arena`); in a terminal, `code-arena doctor` says it, and
there is no terminal command that installs it. A version newer than its own is said, and on the
person's **Update** it is downloaded, checked against the size and SHA-256 listed,
and put in the program's place; a restart runs it (Code Arena 1.7.0 and later
releases do this). It is a click, not silent: nothing replaces itself unasked, and
`update.check` turns the daily look off.

- Publishing an older version does not downgrade anyone.
- With nothing published the address answers 404, and Code Arena looks at its
  GitHub releases instead (unless `update.github` is off).
- The builds are served without signing in: they hold no data.
- Files live in the `code-arena` data volume (`DATA_DIR/code-arena`), which the
  backups hold. About 25 MB a system a version: remove old ones.

### Signing

Without it, a build's integrity rests on the site's TLS and the SHA-256 this same
server lists. With it, Code Arena also checks that the stack's own CA signed the
build. On the host, after adding a version's packages:

```bash
sudo arenactl sign VERSION    # then publish it in Admin → Code Arena
sudo arenactl sign --check    # is the published version signed?
```

The command reads each program out of its release package, stops if the app holds
a different one, and prints the packages' SHA-256 to compare with the release's
`SHA256SUMS` before you confirm. The key stays on the host (`deploy/signing/`);
the app only reads the signature (`DATA_DIR/code-arena-signature`).

Signing is **optional**: a version that was never signed can be published, and is
offered without a signature (Code Arena then checks it against the SHA-256 this
server lists). Once a version has been signed, **only its signed builds are
offered** (a system added later waits for `sign` to be run again, and a list that
no longer matches its signature offers nothing). To stop signing, remove `DATA_DIR/code-arena-signature`'s contents.

Code Arena checks the signature against `code-arena-signing-ca.pem` beside the
program when it is there (put the Arena's `ca.crt` there to pin it), else the CA
it trusts for this Arena, else the system's. It believes the server when it says
a build is unsigned, so signing protects against a build changed or added without
the host's key, as long as the app itself is not taken over. No Authenticode
signature is added to the Windows programs, and Kubernetes installs do not sign.

## Chats in Arena

Each session is a chat of the person's in Arena (`/api/code-arena/chats`): its
messages both ways, kept in step after a compaction on either side, a turn the
web sees as it is written and may queue a message to (`queue/take`), a draft,
and answers' times and usage booked as any chat's.

## Projects

A session in a project (`/project` in the client) counts toward it, as a chat
does, and keeps the project's goals and tasks with the project tools
(`project-work`): the same as a chat's in the project ([chat.md](chat.md#projects)).

## The plan

Its working plan, steps with what done means, the files each changes and how
its check went, is kept with its chat (`/api/code-arena/chats/{id}/plan`), shown
on the web and changed only by the agent.

## Checklists

The person's checklists (`/api/code-arena/checklists`), ticked by the session
as the web's chat ticks them.

## Import and export skills

The person's skills, and their plugins' and assistants', read and added to
(`/api/code-arena/settings`, the skills routes), as on the Skills page.

## What it reads besides

Its capabilities (`/api/code-arena/capabilities`), the person (`me`), models
and their windows (`config`, `tokenize`), memories (`memories`, `recall`,
`import`), preferences, Automations' agents and the workflows of the person's
that run by themselves (`agents`, `scheduled`), and `watch` for what changes on
the web. Every route checks the person's key on each call.
