# Knowledge packs

A knowledge pack is a single file containing a public documentation corpus —
prose, API symbols, and embeddings — ready to search. Build one once, share it,
and everyone else skips the build.

Packs are entirely separate from the private code index. They hold public
documentation, so there is no access control on them and no per-user
filtering: `docs_lookup` and `docs_search` take no identity, and a test asserts
they cannot reach the private index even by mistake.

## What a pack contains

| Table | Holds |
|---|---|
| `pack_meta` | provenance, licence, attribution, embedding model, counts |
| `docs` | one row per page: title, canonical URL, zstd-compressed body |
| `chunks` | heading-aware slices, each carrying its heading trail |
| `api_symbols` | exact name → page + anchor, from the upstream project's own index |
| `doc_links` | the links a page's own text makes to other pages (see [Links between pages](#links-between-pages)); absent in a pack built before 8.11 |
| `docs_fts` | FTS5 terms for lexical search |
| `vec_bin` | 96 bytes/chunk — the coarse Hamming pass |
| `vec_i8` | 768 bytes/chunk — read only to rescore the coarse pass's candidates |

float32 vectors would be 3072 bytes per chunk. At a million chunks that is the
difference between a ~96 MB scan and a ~3 GB one, which is what makes a pack a
file you download rather than a service you host.

## Links between pages

A page says things about other pages: a Markdown link, or a name another page documents (`AC-2`, `CWE-79`, `CreateFileW`).
Every build records them in `doc_links` (source page, target page, `link` or `ref`, how many times), with no model and
no guessing: a `link` is a Markdown link to a page of the pack (a relative path or the page's own URL), which `docs_related`
calls **strong**; a `ref` is a name the page uses that exactly one other page documents (case-sensitive, not an ordinary
word, never a name two pages document), **likely**. A page keeps its 24 best outgoing links, links first, then the most
often named, then the rarest target. The table is recomputed on every build, full or incremental (it depends on every
page and symbol), adds about 1% or less to a pack, and took 8 seconds on the 500 MB iso pack.

`docs_related(doc_path or name)` answers both ways: the pages a page links to (`links_to`) and the pages that link to it
(`linked_from`); `docs_get` says how many of each a page has. A pack built before links has none and says so; add them
to a copy of a pack without rebuilding or embedding anything:

```bash
core-intel pack links packs/grc-1.0.kpack --out grc-with-links.kpack
```

What it is worth, measured on the NIST SP 800-53 pages: the pages that link to a control hold 63% of the controls it lists
as related, against 20% for the ten nearest pages by meaning ([measured](../measurements/pack-links.md)).
Related is not the same as agreeing: read the page before relying on it.

## Which operating system an API arrived in

The Microsoft references keep the OS requirement Microsoft ships in each
page's front matter, and it leads both the symbol contract and the page text:

```
Minimum client: Windows XP [desktop apps only]
Minimum server: Windows Server 2003 [desktop apps only]
Header: fileapi.h
Library: Kernel32.lib
DLL: Kernel32.dll
```

It is populated on **52,506 of sdk-api's 65,908 pages** and **11,275 of the
driver reference's 25,903**, across 285 distinct values running from Windows
2000 Professional to Windows 11 24H2 and Server 2025.

This is the one requirement a header name cannot imply. Knowing an API is
declared in `fileapi.h` says nothing about whether the machine it has to run
on exports the function at all, and that is usually the first thing worth
knowing about a Windows API. With the field captured, `docs_lookup` answers
"what does this need" and `docs_search` can be asked what arrived in a given
release — neither of which was answerable from the pack before, because the
adapter parsed these keys and then dropped them.

The driver reference needs a second axis. A WDF driver targets a KMDF or UMDF
release rather than an OS build, and pages like `WdfDriverCreate` state no OS
at all, so `req.kmdf-ver` and `req.umdf-ver` travel with the OS fields and are
what those pages have instead. Measured on the built pack: of 37,938 symbols,
11,275 state an OS floor, 1,770 state a framework version and no OS, and 12,779
are ordinary function, struct and enum pages with neither — a gap in
Microsoft's own metadata rather than in the parse. sdk-api is unaffected: its
values for both framework keys are empty on every page.

`req.redist` travels with them where it exists (2,893 pages), because a
redistributable is a different kind of requirement from an OS version: the
API is there, and something else has to be installed first.

### An interface method has two names, and only one was indexed

45% of the reference is COM methods. Their pages are titled `IFoo::Bar
(header.h)` and their UIDs spell the same entity `module.IFoo.Bar`. The
adapter indexed the UID form and — because the title regex wanted a kind word
("function", "method", "structure") that a COM title does not carry — never
the documented one. `docs_lookup("IFoo::Bar")` returned nothing at all:
29,557 symbols in the win32 pack were unreachable by the name Microsoft
documents, C++ writes, and every compiler error quotes.

That is the worst shape a miss can take here. The server's instructions read
an empty result as "not documented" and forbid answering from memory, so the
caller does not get a wrong answer — it gets a refusal, and the more carefully
it follows instructions the more convincing the refusal is.

Both spellings are indexed now, which is most of the win32 pack's growth from
87,206 symbols to 118,242. It was found by
the Windows-version evaluation ([measurements](../measurements/pack-measurements.md)), not by a user.

One detail worth keeping in mind if you change the contract format: 253 of
those 52,506 values contain a semicolon — `Windows 10, version 1809 (10.0;
Build 17763)`. `docs_contracts` splits the field on `;` and reads only the keys
it knows, so the trailing fragment is ignored rather than becoming a field.
A test holds that.

## Which Qt version an API is in

The `qt` pack holds the Qt C++ reference from Qt 4 to Qt 6 in one file: the
Qt 4.8.7, 5.15.2 and 6.10.3 documentation sets. Each set is the last release
of its major version. Each says when an API arrived ("This function was
introduced in Qt 5.10") and keeps the obsolete members on their own pages, so
the three cover every 4.x, 5.x and 6.x release.

A page is a document per version, linked to that version on doc.qt.io
(`https://doc.qt.io/qt-6/qstring.html`, `.../qt-5/...`,
`.../archives/qt-4.8/...`), and its title says which: `QString Class (Qt 5.15)`.
Symbols come from qdoc's own `.index` files, which name every class, member
function, signal, slot, property, enum value, typedef, macro and QML type with
its status. A symbol has a row per version that documents it, newest first,
and every row leads with the same line, then the header, the release it
arrived in and the module:

```
Qt 4.8, Qt 5.15, Qt 6.10 in QtCore5Compat; Header: <QRegExp>; Module: QtCore5Compat -- class QRegExp
Qt 4.8, Qt 5.15 (obsolete), not in Qt 6; Header: <QString>; Module: QtCore -- [static] QString QString::fromAscii(const char *str, int size = -1)
Qt 4.8, Qt 5.15, Qt 6.10 (deprecated since 6.4); Header: <QString>; Module: QtCore -- [constexpr] qsizetype QString::count() const -- Use size() or length() instead.
Qt 4.8, Qt 5.15 in QtWidgets, Qt 6.10; Header: <QWidget>; Module: QtWidgets -- [slot] void QWidget::show()
```

"in QtWidgets" marks the version where a name changed module, which is most of
a port from Qt 4 to 5 or from 5 to 6. Class pages carry the same line under
their title ("Documented in: ..."), so a search finds it too.

A search can ask for one version: `lang="qt4"`, `"qt5"` or `"qt6"` scopes
`docs_lookup`, `docs_find` and `docs_search` to that version's pages, and
`lang="qt"` means all three. The pack declares these slices itself (the
`facets` entry of its metadata), so the server needs no list of them, and
`docs_find` names them with the installed sources.

Build it from the offline documentation, unpacked as `qt4/` (Qt 4's
`doc/html`), `qt5/` (`Docs/Qt-5.15.2/<module>`) and `qt6/` (`<module>`) under
one directory. The directory is not a git checkout and `core-intel` has nothing
to `--fetch`: the pack records the three releases as its provenance
(`qt4=4.8.7,qt5=5.15.2,qt6=6.12.1`). The weekly run (below) keeps `qt6/` at the
newest final Qt 6 release itself, from the documentation archives on
download.qt.io; Qt 4 and Qt 5 are finished and their folders stay as they are.

```bash
core-intel pack build --source qt --work-dir .packwork/docsrc/qt --out qt.kpack --version 1.0
```

Member lists (`-members.html`) and the source listings of examples are left
out. Parsing the three sets takes about 10 seconds; the build's time is the
embedding of its 190,970 chunks.

## Governance frameworks: the grc pack

The `grc` pack holds the governance frameworks whose texts may be shared, each
clause a page in its own words: NIST SP 800-53 Rev. 5 (each control and
enhancement, its discussion, related controls and baselines), SP 800-171
Rev. 3, the Cybersecurity Framework 2.0 (with its implementation examples),
the AI RMF 1.0 with its Playbook, and the EU AI Act's articles and annexes.
ISO's, PCI DSS's and the CCM's texts are not shared, so they are not in it;
[docs/compliance](../compliance/README.md) names their clauses, and the
[iso pack](#iso-standards-the-iso-pack) holds ISO's catalogue. The Common
Criteria's texts are shared, in [their own pack](#the-common-criteria-the-commoncriteria-pack).

A clause's id is its symbol (`AC-2(1)`, `03.01.01`, `GV.OC-01`, `GOVERN 1.1`,
`Art.50`, `Annex III`), and each framework is a facet: `lang="nist80053"`,
`"nist800171"`, `"nistcsf"`, `"airmf"` or `"euaiact"` keeps a search to it.
The pages link to each publication (the AI Act's to the article on EUR-Lex).

Its work directory is written from the downloaded sources (the addresses are
in `tools/grc-catalogs.py`), and records their checksums as its provenance:

```bash
python3 tools/grc-catalogs.py --from <the downloaded sources> --texts .packwork/docsrc/grc
core-intel pack build --source grc --work-dir "$PWD/.packwork/docsrc/grc" --out packs/grc-1.0.kpack --version 1.0
```

It has 1,437 pages and 5,349 passages, about 10 MB; the embedding takes a few
minutes on a GPU.

## The Common Criteria: the commoncriteria pack

The `commoncriteria` pack is the Common Criteria in full, and every Protection
Profile its schemes publish:

| Facet | What | Pages |
|---|---|---|
| `cc2022`, `cem2022` | CC:2022 Parts 1 to 5 and the CEM:2022, a page per section | 398, 89 |
| `cc31`, `cem31` | CC 3.1 Revision 5 Parts 1 to 3 and its CEM, still used by many evaluations | 336, 88 |
| `components` | a page per class, family, component and EAL, from the CC's own XML (`cc_2022.xml`, `cc3R5.xml`) | 1,046 |
| `ccra` | the CCRA's supporting documents and operating procedures, the CC and CEM errata, the SOG-IS JIL papers and ENISA's EUCC state-of-the-art documents the CC portal links | 564 |
| `pp` | every PP, PP-Module, PP-Configuration and package of the CC portal's certified, archived and collaborative lists and of NIAP (568 records, 295 archived or sunset), a page per section and a page per PP | 17,868 |
| `sd` | their Supporting Documents (the evaluation activities) | 1,991 |
| `td` | NIAP's 1,002 Technical Decisions, current and archived | 1,002 |

A component's page (`components/FIA/FIA_UAU.2.md`) has its definition in each
edition (its elements with their assignments and selections, hierarchy,
dependencies, management and audit; for a SAR, its developer, content and
evaluator elements and the CEM's work units), then every PP that requires it,
with how: mandatory, conditionally mandatory, optional, selection-based,
objective, implementation-dependent, or in the assurance package it claims
(EAL4 augmented with ALC_DVS.2, as the portal records it). So "which PPs
require FIA_UAU.2?" is one `docs_lookup("FIA_UAU.2")`. The Supporting
Documents with its evaluation activities and the Technical Decisions about it
follow. Extended components (`FCS_TLSC_EXT.1`, 491 of the 835 components the
PPs state) have a page too, listing the PPs that state them.

A PP requires an element where it states it: its id leads a line
(`FCS_COP.1.1/Hash`) with "shall" or an operation after it, and how comes from
the deepest heading above it that says so ("Annex B: Selection-Based Security
Requirements", "A.2 Objective Requirements"). Extended component definitions,
rationales and dependency tables name components without requiring them, and
are left out. An iteration (`/Hash`, `(1)`) and an element (`.1.1`) belong to
their component. NIAP's HTML edition of a PP is read instead of its PDF where
NIAP serves one, and the portal's and NIAP's records of a PP are one page.
The work directory's `requirements.json` holds the same as data: each component
with the PPs that require it, and each PP with its requirements.

Symbols: components, families, classes and EALs (`FCS_COP.1`, `FCS_COP`,
`FCS`, `EAL4`), PPs by their short names and scheme identifiers
(`CPP_ND_V4.0`, `BSI-CC-PP-0098-V3-2021`, `ANSSI-CC-PP-2016/05`, `KECS-PP-1233-2023`), and Technical
Decisions (`TD1024`).

Each page ends with its document's source and terms, which are read from the
document itself:

- the CC and the CEM: the CCRA's Legal Notice, which the CC portal makes
  explicit: every CC user may re-use their text and publish documents that use it;
- NIAP's PPs and Technical Decisions: works of the United States government;
- the collaborative PPs: the CCRA's technical communities', published free;
- the schemes' PPs (BSI, ANSSI, KECS, JISEC, CCN and the others), the CCRA's
  supporting documents, SOG-IS's and ENISA's: their publications, free on their
  sites, most with no terms stated or a bare copyright line, a few that allow
  reproduction outright;
- a document whose notice restricts reproduction ("all rights reserved", "no
  part may be reproduced"), or whose copyright a company or consortium holds
  (GlobalPlatform, Oracle, CAR 2 CAR, REALSEC and others): 47 documents. These
  are pages of their metadata, link and requirements only, never their text,
  and the work directory's `index.json` names them (`metadata_only`), each
  with its notice's own words.

```bash
python3 tools/cc-texts.py --fetch .packwork/cc-sources
python3 tools/cc-texts.py --from .packwork/cc-sources --out .packwork/docsrc/commoncriteria
core-intel pack build --source commoncriteria --work-dir "$PWD/.packwork/docsrc/commoncriteria" --out packs/commoncriteria-1.0.kpack --version 1.0
```

The first fetch is 1,357 files, about 1.2 GB, from www.commoncriteriaportal.org
and www.niap-ccevs.org, and each Technical Decision's text (NIAP answers in some
seconds a request, so it takes about an hour, six at a time). `manifest.json`
records each file's address, SHA-256 and size, and a later fetch takes only the
lists again and what is new in them: a week's new PPs and Technical Decisions.
A list that fails fails the fetch, so a half list never replaces a whole one.
Some links on the portal lead nowhere (six on 2026-11-27); NIAP serves some of
its HTML editions empty, and the PDF is read instead. Writing the pages
(pdftotext reads each PDF once, the text kept by its checksum) takes about a
minute, and gives 23,382 pages, about 200 MB of text. The provenance is the
files' and decisions' checksums. `tools/packs-weekly.py` renews the pack each week.

Not in it: the PPs' certification and maintenance reports (each PP's page
links them), the Security Targets of certified products, and the national
schemes' sites beyond NIAP: the BSI's and ANSSI's certified PPs are on the CC
portal (138 and 62 here), which is where the schemes report them. NIAP's
certificates, validation reports, control mappings and DoD annexes are left
out too. PP-Configurations state no requirements of their own; their pages
name the PPs and modules they combine.

## Rust, Go and virtualization: the rust, golang and virtualization packs

Three packs of documentation under open licences, built by `tools/dev-docs-packs.py` (which also fetches them) and renewed
every week by `tools/packs-weekly.py`.

| Pack | What is in it | Licence |
|---|---|---|
| `rust` | the Book, Reference, Rust by Example, Cargo Book, Rustonomicon, Edition Guide, Async Book, the rustc book (with its lint listing), the Unstable Book, the Style Guide, Clippy's book; the standard library (`std`, `core`, `alloc`) as rustdoc renders it, with each type's methods; the error index (E0001 and on) | MIT OR Apache-2.0 |
| `golang` | the language specification and memory model, Effective Go, the module reference, the guides and release notes of go.dev/doc, the Tour of Go, the `go` command's help (a page per command), and the doc comments of every exported name of the standard library | BSD-3-Clause AND CC-BY-4.0 |
| `virtualization` | Docker (manuals for the engine, Compose, Build, Desktop and Hub; the CLI reference written from Docker's own data files; the Dockerfile and Compose file references), the Compose Specification, Moby, Podman, Buildah and Skopeo manual pages, Kubernetes, kind, K3s, containerd, the OCI image, runtime and distribution specifications, Microsoft's Hyper-V documentation, govmomi and govc, pyvmomi, libvirt | Apache-2.0 AND CC-BY-4.0 AND LGPL-2.1-or-later |

Each source is a facet a search can be kept to (`lang="rust-book"`, `"rust-std"`, `"rust-errors"`; `"go-ref"`, `"go-std"`,
`"go-cmd"`; `"docker"`, `"docker-cli"`, `"podman"`, `"kubernetes"`, `"hyper-v"`, `"vmware"`, `"libvirt"`), and each page links to
its page upstream. A `lang` names the packs that declare a facet of that name too, so the facets carry their pack's name
(Rust's and Go's `std` would otherwise both match). `std` holds what the standard library re-exports from `core` and `alloc`:
those paths (`core::option::Option`, `alloc::vec::Vec`) are symbols of its page.
Names are symbols: Rust paths (`std::vec::Vec`, `Vec::push`, `E0382`, a lint's name), Go's packages and names
(`net/http.Client.Do`, `http.Client.Do`) and commands (`go build`), commands (`docker run`, `podman-run`, `podman run`,
`govc vm.create`) and Dockerfile instructions (`FROM`).

**Left out, and why.** QEMU's documentation (GPL) and the VirtualBox manual (GPL-3.0, in VirtualBox's source) were not taken (no GPL goes into the product); Proxmox VE's documentation is GFDL-1.3 (not fetched), Vagrant's is MIT (not
fetched, found after the sources were agreed). VMware's product documentation is proprietary, so only its open API clients'
documentation (govmomi, govc, pyvmomi) is in. libvirt's documentation is LGPL-2.1-or-later: the pack holds its text, not its code.
containerd's `docs` folder is CC-BY-4.0, as its README says. The Docker Engine API's OpenAPI file, the Kubernetes API reference (generated from the
source) and Clippy's per-lint pages (generated from the source) are not in the packs; the intrinsics of `core::arch` (tens of
thousands of one-line pages) are not either.

```bash
python3 tools/dev-docs-packs.py --fetch .packwork/devdocs-sources --pack rust      # sparse, shallow checkouts and the rust-docs component
python3 tools/dev-docs-packs.py --from .packwork/devdocs-sources --out .packwork/docsrc/rust --pack rust
core-intel pack build --source rust --work-dir "$PWD/.packwork/docsrc/rust" --out packs/rust-1.0.kpack --version 1.0
```

The fetch is about 400 MB for the three (Kubernetes and Docker's documentation, the Go source and the rust-docs component are
most of it). Docker's CLI reference needs PyYAML (`python3-yaml`) to read the data files its site is generated from. The
provenance is each checkout's commit and the rust-docs archive's SHA-256; Go's checkout is at the newest stable release's tag.

## Web applications: the web pack

The web platform and the libraries and tools web applications are most built with, built by `tools/web-docs.py` (which also
fetches its sources) and renewed every week by `tools/packs-weekly.py`. It replaced the `react` pack, which held react.dev only.

| Area | Sources (each also a facet: `lang="react"`) |
|---|---|
| Platform | `mdn` (HTML, CSS, JavaScript, browser APIs, HTTP, SVG, WebAssembly, the glossary and the learning area), `owasp` (cheat sheets) |
| Languages, runtimes | `typescript`, `nodejs`, `deno`, `bun` |
| Frameworks | `react`, `nextjs`, `react-router`, `vue`, `nuxt`, `angular`, `svelte`, `sveltekit`, `astro`, `preact` |
| Servers, data | `express`, `fastify`, `nestjs`, `hono`, `koa`, `trpc`, `graphql`, `apollo-client`, `drizzle`, `typeorm`, `mongoose`, `authjs`, `better-auth` |
| State, forms | `redux-toolkit`, `redux`, `zustand`, `jotai`, `mobx`, `tanstack-query`, `tanstack-router`, `tanstack-table`, `tanstack-form`, `swr`, `react-hook-form`, `zod` |
| Interface | `mui`, `shadcn`, `radix`, `chakra`, `antd`, `bootstrap`, `sass`, `postcss`, `d3`, `chartjs`, `threejs`, `date-fns` |
| Build, test, tooling | `vite`, `webpack`, `rollup`, `vitest`, `jest`, `playwright`, `cypress`, `testing-library`, `storybook`, `eslint`, `prettier`, `biome`, `npm`, `pnpm`, `yarn`, `turborepo`, `nx` |

The graphql site moved its pages to `src/content/learn` and `src/content/faq` (2027-01-01); a source whose folders vanish stops the whole web build with "its documentation moved; fix SOURCES".

Not in it: the documentation of Tailwind CSS (not open), Redis (non-commercial), Prisma, Solid, Socket.IO, i18next, SWC and
Sequelize (no licence), and of esbuild, Motion and Workbox, which keep it outside their repositories. Each source's licence file is
a page (`licenses/NAME.md`). Of the TanStack libraries the framework-independent and React pages are taken.

```bash
python3 tools/web-docs.py --fetch .packwork/web-sources          # about 1.2 GB the first time
python3 tools/web-docs.py --from .packwork/web-sources --out .packwork/docsrc/web
core-intel pack build --source web --work-dir "$PWD/.packwork/docsrc/web" --out packs/web-1.0.kpack --version 1.0
```

## Java: the java pack

Java SE 8 to the newest release, built by `tools/java-docs.py` (which also fetches its sources) and renewed every week by
`tools/packs-weekly.py`.

| Part (`lang`) | What is in it | Source and licence |
|---|---|---|
| `java-api` | a page per public type of the exported packages of Java 8, 11, 17, 21, 25 and the newest release, from the newest one that has it, with each documented member: the release it came in (`@since`), the releases here that have it, deprecation, and removal | doc comments in the `src.zip` of Eclipse Temurin's builds: GPL-2.0-only WITH Classpath-exception-2.0 |
| `java-releases` | per release from 8: the language changes (`javax.lang.model.SourceVersion`'s words, javac's list of language features, the JEP or JSR named there), the new APIs with their first sentence, and what is gone | the same sources |
| `java-tools` | the manual pages of `java`, `javac`, `jshell`, `jlink`, `jpackage`, `jar`, `jcmd` and the other commands, of the newest release | openjdk/jdk: GPL-2.0-only |
| `maven` | Maven's guides, the POM and settings references, and its other documentation pages | apache/maven-site: Apache-2.0 |

Names are symbols: `java.util.stream.Stream`, `Stream`, `Stream.toList`, `java.lang.Thread.ofVirtual`, `javac`, `Java 21`.
The releases compared are the long-term ones and the newest, so a removal says by which of them it happened ("gone by
Java 21, last here in 17"); an addition says its exact release, from `@since`.

**The GPL.** The pack passes OpenJDK's documentation text on as data, under its own licence: the licence's text is a page
of the pack (`licenses/openjdk.md`), its attribution says what was changed, and its source versions name the builds the
text was read from. No method body or other code of the JDK is in the pack, and none of it is in the product.

**Left out, and why.** Oracle's documentation, the Java Language and Virtual Machine Specifications and the tutorials
(Oracle's documentation redistribution policy forbids public redistribution); the JEP texts (openjdk.org's terms of use
forbid fetching its pages by program); Gradle's manual (CC BY-NC-SA 4.0: non-commercial); the Jakarta EE specifications
(not yet: their licence needs its own reading).

```bash
python3 tools/java-docs.py --fetch .packwork/java-sources        # about 1 GB the first time: a src.zip per release is kept
python3 tools/java-docs.py --from .packwork/java-sources --out .packwork/docsrc/java
core-intel pack build --source java --work-dir "$PWD/.packwork/docsrc/java" --out packs/java-1.0.kpack --version 1.0
```

The downloaded JDKs are only read (their `src.zip` is taken out and the rest deleted), never run, and their SHA-256 is
checked against the one Adoptium publishes.

## Copyright law: the law pack

The `law` pack is copyright and related rights law of many places, from sources whose terms allow it to be shared.
**It is legal information, not legal advice.** Laws change: every passage's heading names the jurisdiction, the
provision, the version of the text and the day it was retrieved, and says so.

| Jurisdiction | What | Source and terms |
|---|---|---|
| International | TRIPS, WCT, WPPT, Marrakesh Treaty (each article); which copyright treaties each country is party to | EU Official Journal (Decision 2011/833/EU); US Copyright Office Circular 38A (public domain) |
| International | Berne, Rome, Beijing and Universal Copyright Conventions: **summaries written for the pack, not their texts**, with links | written here |
| European Union | the copyright directives and the Portability Regulation (each article, recitals); Court of Justice judgments | publications.europa.eu (Decision 2011/833/EU); Court of Justice, reproduction authorised |
| United States | 17 U.S.C., 37 CFR chapters II and III, the Compendium, circulars, leading opinions | public domain; Caselaw Access Project (CC0) |
| United Kingdom | CDPA 1988 and three instruments, revised text | legislation.gov.uk, Open Government Licence v3.0 |
| Canada | Copyright Act | Justice Laws, Reproduction of Federal Law Order |
| Australia | Copyright Act 1968, newest compilation | Federal Register of Legislation, CC BY 4.0 |
| Ireland | Copyright and Related Rights Act 2000, **as enacted** | irishstatutebook.ie, Oireachtas PSI Licence, CC BY 4.0 |
| Japan | Copyright Act: official Japanese text, and the English translation (which lags it) | e-Gov Laws, Japanese Law Translation, Public Data License 1.0 |
| Germany | Urheberrechtsgesetz, in German | gesetze-im-internet.de, official work |
| Spain | Texto refundido de la Ley de Propiedad Intelectual, in Spanish | boe.es open data, reuse authorised |
| Switzerland | Copyright Act, English translation | Fedlex, official texts not protected |
| Licences | SPDX License List, Creative Commons legal code and FAQ | CC0, CC BY 4.0; each licence's text its author's |

Left out, because their terms or sites refuse it:

- **WIPO Lex:** forbids automated queries, bulk acquisition and redistribution; the pack only links to it. The English
  texts of Berne, Rome and Beijing come from there, so they are summarised, not copied.
- **UK judgments (Find Case Law):** computational analysis, indexing included, needs a licence from The National Archives.
- **Germany's English translations:** private, non-commercial use only. **UNESCO's texts:** no automated access or text mining.
- **Singapore, France (Légifrance), New Zealand:** their sites refuse scripts or ask a bot check.
- **India, Brazil, Hong Kong, China, Korea and others:** unreachable from the build host or terms not established.
- Commentary, textbooks and publishers' databases, always.

A citation is a symbol: `17 U.S.C. § 107`, `37 CFR 202.1`, `CDPA s.30`, `DSM art.17`, `InfoSoc art.5`,
`TRIPS art.13`, `Berne art.9`, `C-5/08`, `510 U.S. 569`, `Japan Copyright Act art.51`, `UrhG § 51`, `CopA art.25`,
an SPDX identifier. Facets keep a search to a place: `law-intl`, `law-us`, `law-eu`, `law-uk`, `law-ca`, `law-au`,
`law-ie`, `law-jp`, `law-de`, `law-es`, `law-ch`, `law-licences`, `law-us-cases`, `law-eu-cases`.

```bash
python3 tools/law-texts.py --fetch .packwork/law-sources
python3 tools/law-texts.py --from .packwork/law-sources --out .packwork/docsrc/law
core-intel pack build --source law --work-dir "$PWD/.packwork/docsrc/law" --out packs/law-1.0.kpack --version 1.0
```

The fetch needs git and pdftotext and takes about 80 MB and a quarter of an hour (publications.europa.eu answers
slowly). Judgments never change, so one fetched is kept; statutes and licence lists are fetched again each week
(`tools/packs-weekly.py`). The provenance is a hash of each jurisdiction's words, so an unchanged week keeps the pack.

## Software testing: the qa pack

Quality assurance and testing, security testing of your own software included, built by `tools/qa-docs.py` (which also
fetches its sources) and renewed every week by `tools/packs-weekly.py`. A page's heading names its tool, release and
area, and every page ends with its source and licence.

| Area (`lang`) | What is in it | Licences |
|---|---|---|
| `qa-unit` | pytest, Jest, Vitest, JUnit, TestNG and Mockito (their doc comments), xUnit.net, NUnit, GoogleTest | MIT, EPL-2.0, Apache-2.0, BSD-3-Clause |
| `qa-functional` | Playwright, Cypress, Selenium, the W3C WebDriver specification, Appium, REST Assured | Apache-2.0, MIT, W3C Software and Document |
| `qa-performance` | Apache JMeter, Locust | Apache-2.0, MIT |
| `qa-accessibility` | WCAG 2.2 with its Understanding and Techniques documents (words unchanged; the generated lists of associated techniques and the figures are not copied), axe-core | W3C Document License, MPL-2.0 |
| `qa-security` | OWASP MASTG, MASVS and MASWE, ZAP, Trivy, AFL++, libFuzzer, Google's fuzzing guides, OSS-Fuzz, NIST SP 800-115, 800-218, 800-218A and IR 8397 | CC-BY-SA-4.0, MIT, Apache-2.0, AGPL-3.0-or-later (AFL++), US government works |
| `qa-practice` | NIST SP 800-142 and 500-235, Wikipedia's articles on test design, levels, types and management | US government works, CC-BY-SA-4.0 |
| `qa-standards` | the testing standards of ISO's catalogue, **without their texts** | ODC-By 1.0 |

Each tool is a facet too (`qa-playwright`, `qa-pytest`, `qa-wcag`, ...). Names are symbols: `test.each`, `Page.goto`,
`color-contrast`, `MASTG-TEST-0001`, `SC 1.4.3`, `ISO/IEC/IEEE 29119-4`.

**Not repeated:** OWASP's testing guide (WSTG), ASVS, Cheat Sheets and Top 10s, CWE and CAPEC are in the security pack;
`unittest` in python; Go's and Rust's testing in golang and rust. **Left out for their terms or as not fetched:** ISTQB's
syllabi, OSSTMM, PTES, Postman, k6's, Gatling's and Semgrep's documentation, TestNG's site, REST Assured's wiki, WebDriver BiDi.

```bash
python3 tools/qa-docs.py --fetch .packwork/qa-sources
python3 tools/qa-docs.py --from .packwork/qa-sources --out .packwork/docsrc/qa
core-intel pack build --source qa --work-dir "$PWD/.packwork/docsrc/qa" --out packs/qa-1.0.kpack --version 1.0
```

The fetch needs git, curl and pdftotext and takes about 600 MB.

## Digital forensics: the forensics pack

Digital forensics and incident response, from the hardware and network devices to the operating system, the software and the
logs, for defensive and educational use: how to collect, preserve and interpret evidence, not how to intrude. Built by
`tools/forensics-docs.py` (which also fetches its sources) and renewed every week by `tools/packs-weekly.py`. A page's heading
names its source, release and area, and every page ends with its source and licence; each repository's licence files are pages
under `licenses/`.

| Area (`lang`) | What is in it | Licences |
|---|---|---|
| `forensics-methods` | NIST SP 800-86, 800-101r1, 800-61r3, 800-92 (and the 800-92r1 draft), 800-72, 800-147, 800-193, 800-82r3, IR 8387 and IR 8428; the NIJ's guides for first responders and electronic crime scenes; CISA's incident and log guidance; RFCs on evidence, syslog (3164, 5424-5426, 5848), time (5905), flow export (7011, 7012, 3954), SNMP, Kerberos, TLS and e-mail; the list of what is link-only | US government works, IETF Trust |
| `forensics-device` | the guides written for the pack for Cisco, MikroTik, HPE and Aruba, Juniper, Fortinet, Palo Alto, Ubiquiti, and BMCs, UEFI, Secure Boot and the TPM; ntc-templates' per-platform `show` commands (what each shows), DMTF Redfish schemas, pan.dev's PAN-OS documentation, the NSA's hardware and firmware guidance, CHIPSEC, flashrom, OpenOCD, UEFITool, binwalk | written for the pack, Apache-2.0, BSD-3-Clause, MIT, CC0, GPL-2.0 |
| `forensics-os` | ForensicsWiki, ForensicArtifacts (where each artifact lives), libyal's format specifications (NTFS, EVTX, registry, LNK, Prefetch, ESE, PFF, EWF, BitLocker, APFS, ext, XFS, VSS), the Linux kernel's file-system and kdump documents, Linux Audit's record types, systemd's journal, Sysinternals, OSSEM and its Windows, Linux and macOS event dictionaries (4688 and the others), Yamato Security's log-setting guide, ALEAPP, iLEAPP and mac_apt's artifacts, Microsoft 365 and Entra audit logs, Google Cloud audit logs, about a hundred Wikipedia articles, and guides written for the pack (acquisition, Windows, Linux and macOS) | CC-BY-SA-2.5, Apache-2.0, **GFDL-1.3-or-later** (libyal's documents), MIT, GPL, LGPL-2.1, CC-BY-4.0, CC-BY-SA-4.0 |
| `forensics-software` | nginx, Apache HTTP Server, SQL Server auditing, YARA, capa, FLOSS, oletools | BSD-2-Clause, Apache-2.0, CC-BY-4.0, MIT |
| `forensics-detection` | Sigma's specification and rules, MITRE ATT&CK (enterprise, mobile, ICS), D3FEND, CAR, Zeek's log fields and documentation, Suricata, Wireshark's user guide and manual pages, Splunk's data-source documentation, and a guide to log analysis methods | DRL-1.1, MITRE terms, MIT, Apache-2.0, BSD-3-Clause, GPL-2.0, CC-BY-4.0 |
| `forensics-tools` | Plaso, Timesketch, GRR, Velociraptor's artifacts, osquery's tables, The Sleuth Kit, Autopsy, bulk_extractor, MemProcFS, LiME, AVML, WinPmem | Apache-2.0, AGPL-3.0, GPL-2.0, IBM-PL-1.0 and others, MIT |

Each source is a facet too (`forensics-sigma`, `forensics-attack`, `forensics-zeek`, `forensics-artifacts`, `forensics-rfc`,
`forensics-nist`, `forensics-vendors`, ...). Names are symbols: event ids (`4688`, `Event 4688`), ATT&CK ids (`T1059.001`),
Sigma rule titles and ids, artifact names (`WindowsPrefetchFiles`), osquery tables, RFCs (`RFC 5424`) and NIST publications (`SP 800-86`).

**Not repeated:** CVEs and the weakness lists are in the advisories and security packs, governance frameworks in grc, ISO's catalogue
in iso, virtualization and hypervisor documentation in virtualization, scripting in scripting.

**Link only, in `methods/links`** (copyright, terms, or a site that refuses scripts): ISO/IEC 27037, 27041, 27042 and 27043, SWGDE's
and ACPO's guides, the NSA's Cisco password and network infrastructure guides (media.defense.gov answers scripts with 403), vendors'
manuals (Cisco, MikroTik, HPE, Dell and the others), Apple's APFS reference and platform security guide, Volatility 3's
documentation (its own licence), Velociraptor's documentation site (CC BY-NC-SA), MVT, SANS posters, Elastic's detection rules
(Elastic License 2.0), the AWS CloudTrail guide. The vendor guides are written for the pack from public documentation, with no
vendor text copied.

**Note on libyal:** the format documents under `documentation/` are under the GNU Free Documentation License 1.3 or later (© Joachim
Metz), not the licence of the libraries' code (LGPL-3.0-or-later); each page carries its licence notice.

```bash
python3 tools/forensics-docs.py --fetch .packwork/forensics-sources
python3 tools/forensics-docs.py --from .packwork/forensics-sources --out .packwork/docsrc/forensics
core-intel pack build --source forensics --work-dir "$PWD/.packwork/docsrc/forensics" --out packs/forensics-1.0.kpack --version 1.0
```

The fetch needs git, curl and pdftotext and takes about 1.3 GB (the Linux kernel and the larger repositories as sparse checkouts);
it is polite to the sites (a second between RFC and Wikipedia requests).

## ISO standards: the iso pack

The `iso` pack is ISO's catalogue of every deliverable, as ISO publishes it in
[ISO Open Data](https://www.iso.org/open-data.html) under the Open Data Commons
Attribution License v1.0 (ODC-By 1.0): 81,910 deliverables (International
Standards, technical specifications and reports, guides, PAS, IWAs, the old
ISO Recommendations, and their amendments and corrigenda), 810 technical
committees and the ICS. A page per deliverable gives its reference, English and
French titles, status and stage, type, edition, publication date, pages,
languages, committee, ICS codes, what it replaces and what replaced it, its
amendments and corrigenda, the other editions and drafts of its number, and
its abstract as the open data gives it. A page per committee and per ICS code
lists their deliverables.

The standards' texts are ISO's and sold, so they are not in it, and neither
is anything from ISO's Online Browsing Platform (its terms forbid scraping).
ISO's Publicly Available Standards site (standards.iso.org/ittf) is closed;
the free copies the ISO and IEC webstores now give are for the reader's own
use, not to be shared, so none of them is in the pack either. Every page links
to the standard's page on iso.org. ISO/IEC 27001 and 27002 link, too, to
Farzan Arena's own mapping of its controls
([iso27001.md](../compliance/frameworks/iso27001.md)), which names their
controls.

| Status (facet) | Deliverables | Stages |
|---|---|---|
| `current` | 26,600 | 60.60 published and 90 review, and a withdrawal not yet decided (95.20, 95.60) |
| `withdrawn` | 29,860 | 95.99 |
| `development` | 5,397 | 00 to 60.00 |
| `cancelled` | 20,053 | a project deleted or abandoned (xx.98) |

`committees` (860 pages: ISO's 810 and those its deliverables name that it no
longer lists) and `ics` (1,381) are facets too.

A reference is a symbol (`ISO/IEC 27001:2022`, `ISO/DIS 9001`,
`ISO/IEC 27001:2022/Amd 1:2024`), and so is its undated number, on the
edition that is current, else the newest there is: `ISO 9001` finds ISO
9001:2026, `ISO 8601` (now in parts) its last edition, `ISO 8601-1` the part.
An ISO/IEC number answers to `ISO 27001` too, where no ISO deliverable has that
number. Committees (`ISO/TC 176/SC 2`, `ISO/IEC JTC 1/SC 27`) and ICS codes
(`ICS 35.030`, `35.030`) are their pages' symbols. A withdrawn standard's page
says what replaced it, and a search finds a standard by its title, abstract,
committee or ICS.

```bash
python3 tools/iso-catalog.py --fetch .packwork/iso-sources
python3 tools/iso-catalog.py --from .packwork/iso-sources --out .packwork/docsrc/iso
core-intel pack build --source iso --work-dir "$PWD/.packwork/docsrc/iso" --out packs/iso-1.0.kpack --version 1.0
```

The fetch is three files, about 79 MB (the deliverables' JSON Lines, 76 MB;
the committees', 2 MB; the ICS's XML, 0.5 MB); writing the pages takes 15
seconds. The pack has 84,151 pages, 218,719 passages and 135,065 symbols, about
476 MB; its first build (2026-11-27) embedded for about half an hour on one GPU.
The provenance is the three files' SHA-256s. ISO renews the open data
each day, so `tools/packs-weekly.py` builds the pack again every week, and the
embedding cache keeps that to the pages that changed.

## Security: the security pack

The `security` pack is what is known of software weaknesses and how to find
and fix them, for the security review and Fix it:

| Source | What | Symbols | Licence |
|---|---|---|---|
| MITRE CWE | each weakness: consequences, detection, mitigations, the demonstrative examples (bad and good code), observed CVEs, related attack patterns | `CWE-89` | MITRE's terms of use |
| MITRE CAPEC | each attack pattern: execution flow, prerequisites, mitigations, the weaknesses it uses | `CAPEC-66` | MITRE's terms of use |
| OWASP Cheat Sheet Series | how to fix, by topic and framework | the cheat sheet's title | CC BY-SA 4.0 |
| OWASP ASVS 5.0 | a page per section, each requirement with its level | `V6.2.1` | CC BY-SA 4.0 |
| OWASP WSTG | each test | `WSTG-INJT-05` | CC BY-SA 4.0 |
| OWASP Top 10s | web 2025 and 2021, API 2023, LLM applications 2025 | `A05:2025`, `API1:2023`, `LLM01:2025` | CC BY-SA 4.0 |
| CodeQL query help | each security query's help, metadata and examples (never the engine) | `cs/sql-injection` | MIT |
| .NET security rules | each rule of the Security category | `CA2100` | CC BY 4.0 |
| Bandit, gosec, eslint-plugin-security | each check or rule, with its CWE | `B608`, `G201`, `security/detect-object-injection` | Apache-2.0 |

Each page ends with its source and licence. Facets keep a search to a source:
`cwe`, `cwe-top25` (the 2025 Top 25), `capec`, `cheatsheets`, `asvs`, `wstg`,
`top10`, `api-top10`, `llm-top10`, `codeql` and `codeql-<language>`
(`codeql-csharp`, `codeql-python`...), `dotnet-rules`, `bandit`, `gosec`,
`eslint-security`. Not taken: Semgrep's registry rules and the SEI CERT wiki,
whose terms do not allow redistributing them, and the CIS benchmarks.

```bash
tools/fetch-security-sources.sh
python3 tools/security-texts.py --from .packwork/docsrc/security --out .packwork/docsrc/security-texts
core-intel pack build --source security --work-dir "$PWD/.packwork/docsrc/security-texts" --out packs/security-1.0.kpack --version 1.0
```

The fetch takes about 50 MB (shallow, sparse clones and MITRE's XML), each
repository's commit and each catalogue's version recorded as the provenance.
The pack has 2,676 pages, 3,023 symbols and 24,675 passages, about 45 MB; the
embedding takes about two minutes on a GPU.

## Known vulnerabilities: the advisories pack

The `advisories` pack holds GitHub's reviewed security advisories (the
GitHub Advisory Database, CC BY 4.0) for npm, NuGet, PyPI, Maven, Go,
crates.io, RubyGems, Packagist and the rest, each marked when CISA's Known
Exploited Vulnerabilities catalog lists its CVE. A page per advisory (its
summary, CVEs, severity and CVSS vector, CWEs, the versions it affects and
the versions that fix them, its details and references); its `GHSA-…` id and
each `CVE-…` are symbols, and each ecosystem a facet (`npm`, `nuget`, `pypi`,
`maven`, `go`, `crates`, `rubygems`, `packagist`, `other`). Withdrawn
advisories are left out.

Beside its pages it carries a table of what each advisory affects (the
package, and the versions from where it was introduced up to the fix or the
last affected one), which the `deps_check` tool matches a repository's
locked versions against with no model. NVD's own records are not taken:
their CVEs are the advisories' aliases.

Core Intel renews it itself. With `CORE_INTEL_ADVISORIES_RENEW_HOURS` set (the
stack sets 24), the server renews an installed advisories pack when it is
that old, and Admin → Packs has **Renew** for any time. A renewal fetches
again what changed in the advisory database and the KEV catalog, writes the
pages, and builds the pack over the one installed. Only the advisories that
changed are embedded again, with the stack's own embedder. On a connected
machine that builds packs for offline hosts:

```bash
core-intel pack renew --packs-dir packs
core-intel pack index --packs-dir packs --out packs/index.json --base-url https://packs.example.com/ advisories
```

An offline host then takes it with `core-intel pack update` (or in a bundle made
with `./arenactl bundle --packs`). The
first fetch is a shallow, sparse clone of the reviewed advisories (about
340 MB unpacked, two minutes) and the KEV catalog (2 MB); after that only
what changed comes down. The first build embeds every advisory (some
220,000 chunks: two hours on a GPU); a daily renewal embeds a few hundred.
Google's OSV storage is not used, as it refuses some locations. On 2026-10-27: 36,038
advisories, 67,652 affected ranges, 1,760 known-exploited CVEs.

### deps_check and sbom

`deps_check` reads a project's lock files and manifests at any commit (a
merge request's head, a branch, a tag or a commit), as the person asking:
npm's `package-lock.json`, `yarn.lock` and `pnpm-lock.yaml`; NuGet's
`packages.lock.json`, `PackageReference` and `Directory.Packages.props`;
pip's `requirements*.txt`, `poetry.lock`, `uv.lock` and `Pipfile.lock`;
`go.mod` and `go.sum`; `Cargo.lock`; Maven's `pom.xml` and Gradle's build
files; `Gemfile.lock`; `composer.lock`. Vendored code (`node_modules`,
`vendor`, `third_party`) is left out. Each pinned version is compared as its
ecosystem orders versions (SemVer, PEP 440, Maven's, RubyGems') with every
range an advisory gives for the package. Each finding gives the package and
version, whether the project asks for it itself or which package brings it
in, the file and line, the advisory and its CVEs, severity and CWEs, whether
it is known to be exploited, the version that fixes it and the smallest
upgrade that fixes all of its advisories; the known-exploited and most
severe come first, and the answer says how old the advisories are.

`sbom` gives the same packages as a CycloneDX 1.5 bill of materials, each
with its package URL.

### scan_at

`scan_at` runs the security scanners on a project at any commit, as the
person, within their GitLab rights. It works only where the `scanners`
feature is installed (`CORE_INTEL_SCANNERS_URL`); elsewhere the answer says how
an admin turns it on. Core Intel sends the commit's files from the project's
mirror (`git archive`). With `history` (the default) it sends a git bundle
of the commit instead, so gitleaks reads every commit before it too. The
bundle's ref (`refs/arena/scan/...`) is removed again, and nothing sent is
kept on either side. A history over 1 GB is sent as the commit's files
alone.

The scanners run in `deploy/services/scanners`, on a network shared with
Core Intel only, with no way out:

- opengrep's engine with Arena's own rules (`rules/`, one file per language,
  each rule with its CWE, severity and confidence). The image is not built
  unless every rule finds its weak examples and none of its fixed ones;
- Bandit for Python;
- gitleaks for secrets, redacted: the answer has where a secret is, never
  its text;
- Trivy's checks of configuration (Dockerfiles, Kubernetes, Helm,
  Terraform), the ones built into Trivy.

Findings on the same line are folded into one, with every scanner and rule
named. gosec and the .NET analyzers are not there: they build the project,
which fetches its packages.

A change not committed anywhere yet (Fix it's, before its merge request) is
scanned from its files: the app posts them to `/admin/scan-files` (Core Intel's
admin token, never a model's tool), up to 200 files and 20 MB, paths inside
the repository only, and Core Intel sends them to the scanners as a tar, with no
history.

## Uploading packs from the browser

Admin → Packs → **Add a pack** → **Upload a file** takes a `.kpack`, a zip of packs, or the files of a release together
(`packs-*.kpack`, `SHA256SUMS`, `index.json`, as the weekly job publishes them) from your computer. The server stores them
in an upload folder of the packs directory (never searched there), reads each pack's `pack_meta`, and shows what
installing would do before anything changes:

| Shown | Meaning |
|---|---|
| New | no pack of that name is installed |
| Newer than installed / Same version, other content | replaces the installed one |
| Already installed | the very same file; nothing to do |
| Older than installed | held back unless you tick **Replace with an older version** |
| Far fewer pages | fewer than half the installed pack's pages; held back unless you say yes |
| Cannot be searched here | built with another embedding model, dimension or pack format |
| Not a pack / Checksum differs | not a SQLite pack, or its SHA-256 is not the one `SHA256SUMS` or `index.json` lists: never installed |

A zip is read for its `.kpack`, `SHA256SUMS` and `index.json` only, by base name (a path in it is never used), at most 500
entries; sizes are counted as it is unpacked. One upload takes 4096 MB at most (the app's limit; the core-intel service's own is the same by default and
`CORE_INTEL_PACK_UPLOAD_MAX_MB` there only lowers it) An upload not applied
is taken away after a day. Installing goes through the same code as installing from a URL (`Registry.Install`: a checksum
is checked when one is listed); each upload and each install is in the audit log (`core-intel.packs.upload`,
`core-intel.packs.upload_apply`, with the old and new version). The API: `POST /api/admin/core-intel/packs/upload?filename=…&upload=…`
(the file's bytes; `upload` adds to one begun), `GET …/packs/upload/{id}`, `POST …/packs/upload/{id}/apply`
(`{names, allowOlder, allowFewerPages}`), `POST …/packs/upload/{id}/discard`; all need `core-intel.packs`.

## Using packs

Everything below works without a GitLab config. `--packs-dir` exists precisely
so the public tooling stands alone; `--config` is also accepted and reads
`packs.dir` from it.

```bash
core-intel pack list --packs-dir ~/.core-intel/packs
```

```bash
core-intel pack install https://example.org/python-3.13.kpack --sha256 <digest> --packs-dir ~/.core-intel/packs
```

A pack that fails its checksum is **not installed** — no file, no registry
entry. A truncated download silently becoming a half-empty knowledge base is
the failure this check exists to prevent, so always pass `--sha256` when
installing from a URL.

```bash
core-intel pack info python --packs-dir ~/.core-intel/packs
```

`info` prints provenance, licence and attribution in full. **That output is how
you meet the redistribution obligation** — a pack is built from someone else's
documentation, and it stays redistributable only while it says whose it is and
under what terms.

```bash
core-intel pack remove python --packs-dir ~/.core-intel/packs
core-intel pack update --index-url https://example.org/packs/index.json --packs-dir ~/.core-intel/packs
```

`update` compares every installed pack against a published index and installs
the newer ones. A pack that is not in the index — a locally built one, say —
is left alone and reported, rather than removed or failed on. A pack whose
download fails its checksum leaves the **working pack in place**: updating is
the one operation here that can destroy something that currently works, so the
new artifact is verified before the old one is replaced.

## Publishing an index

`update` reads a JSON index, and `pack index` writes one:

```bash
core-intel pack build --source python --work-dir /tmp/cpython \
  --out /srv/packs/python-3.13.kpack --version 3.13 --fetch
core-intel pack index --packs-dir /srv/packs \
  --base-url https://packs.example.org \
  --out /srv/packs/index.json
```

Then serve that directory over HTTP and point `--index-url` at the file. The
index looks like this:

```json
{
  "schema": 1,
  "packs": [
    {
      "name": "python",
      "version": "3.13",
      "url": "https://packs.example.org/python-3.13.kpack",
      "sha256": "1f0c…",
      "size_bytes": 41234567,
      "license": "PSF-2.0",
      "attribution": "…",
      "source_commit": "…"
    }
  ]
}
```

`--base-url` is where the packs will be **served from**, not where they sit on
the machine that built them; each entry's `url` is that base joined with the
pack's filename. The checksum is computed from the artifact at publish time, so
an index cannot claim a digest the file does not have — which is the failure the
mandatory checksum exists to catch. A file in the directory that is not a
readable pack is skipped and named in a `skipped` list rather than published,
because an entry pointing at something uninstallable fails on the *consumer's*
machine, where the cause is much harder to see.

`pack index` also takes a pack name to publish a subset, for a directory that
holds several versions.

## The week's packs

Each week the packs are built again from their sources and released, so a
stack's documentation, weaknesses and advisories keep up:

```bash
tools/packs-weekly.py --dry-run           # what is new upstream; nothing fetched or built
tools/packs-weekly.py                     # this week's packs in packs/, NAME-YYYY.MM.DD.kpack
tools/packs-weekly.py --publish           # and the GitHub release packs-YYYY.MM.DD
```

For each pack in turn it fetches its source again (git repositories as a
shallow fetch of their branch; SQLite's and cppreference's newest archives;
the security, GRC, ISO and Common Criteria sources through their scripts; the advisories through
`core-intel pack renew`), each swapped in only when whole. A pack whose source
is the one its newest build came from is kept as it is. The others are built
by the core-intel image against a temporary embedder on the GPU (the stack's
model, nomic-embed-text; `--cpu` without a GPU, `--embed-url` for a server of
your own). The embedding cache beside the packs (`packs/.embcache.db`) holds
every passage embedded before, so a week embeds only what changed. A new pack
with another embedding model, or with less than 80% of the pages of the one
before (an upstream that changed shape), is kept out as `FILE.held` and named;
`--force` takes it.

`packs/index.json` then lists the newest pack of each name with its checksum
and where it is served: `--publish` uploads the week's new packs, the index and
`SHA256SUMS` to the release `packs-YYYY.MM.DD` (made as a draft, each file uploaded on its own by curl, an
upload that stalls cut and tried again, by turns straight and through `--proxy`, and the release shown only once
it holds them all; a run again that day takes it up, sending only the packs it lacks), and a pack unchanged that week
stays where it was released (`packs/published.json` remembers). A stack takes
them with Admin → Packs → **Update all** (`CORE_INTEL_PACK_INDEX_URL` set to
the release's `index.json`), and an offline one from the next bundle
(`./arenactl bundle --packs` takes the newest pack of each name). A pack loaded
from the pack library moves to the newest of its name there when Core Intel
starts, so the packs an upgrade brings are searched at once.

Older weeks stay in `packs/` (an installation may have one loaded);
`--prune` moves all but the two newest of each name into `packs/superseded/`.
`--until HH:MM` (UTC) starts no pack after that time, for a run that must not
overlap something else; `--proxy http://HOST:PORT` sends the downloads through
a proxy. `--library DIR` renews the packs/ and .packwork/ of another checkout
(the live one, whose packs/ the stack and the bundle read) with this checkout's code, so a clean worktree of
main can run it while the live checkout has edits of its own. Qt is renewed like
the others: when download.qt.io has a newer final release of Qt 6, its
documentation archives are fetched, each checked against its SHA-1.

To run it every week, `tools/systemd/` has a user service and timer
(Fridays at 02:00): copy both into `~/.config/systemd/user/`, then
`systemctl --user enable --now arena-packs-weekly.timer`.

## Building a pack

Requires the embedding server the stack runs (`llamacpp-embed`, nomic-embed-text)
reachable at `CORE_INTEL_EMBED_URL` -- the same model the index uses, so a pack's
vectors and a query's vectors share one space:

```bash
export CORE_INTEL_EMBED_URL=http://localhost:8081   # or wherever llamacpp-embed answers
```

```bash
core-intel pack build --source python --work-dir /tmp/cpython --out python-3.13.kpack --version 3.13 --fetch
```

`--fetch` clones or updates the source first. Without it, `--work-dir` must
already be a checkout **whose repository root is that directory** — `git
rev-parse` searches upwards, so a work directory merely sitting inside another
repository would otherwise record that repository's commit as the pack's
provenance.

Available sources: `python`, `web`, `cpp`, `dotnet`, `scripting`, `sqlite`,
`cppreference`, `qt`, `grc`, `iso`, `law`, `commoncriteria`, `forensics`, `security`, `advisories`, `debugger`, `algorithms`, `system-design`, the two composites
`win32` and `wdk` (API reference *and* samples in one pack), and the halves on
their own — `win32-docs`, `wdk-docs`, `win32-samples`, `wdk-samples`.
`core-intel pack build --help` prints the list.

A build refuses to produce a pack whose source records no licence,
licence URL, or attribution. It also writes to a temporary file and renames on
success, so a failed build leaves no output and does not destroy an existing
pack at that path.

## The embedding model is pinned

Every pack records the model and dimension it was built with, and a pack built
with a different model is refused for semantic search — vectors from different
models are not comparable, and mixing them produces plausible-looking, subtly
wrong results.

A mismatched pack still installs and still serves `docs_lookup` and lexical
search, which do not depend on the embedding space. `core-intel pack list` marks it
`[INCOMPATIBLE]`, and `docs_search` returns a message naming the pack and the
model rather than a traceback.

Because the model is pinned globally, vectors from *different packs* do occupy
the same space — so results from a Python pack and a React pack are ranked
against each other directly, with no per-pack normalisation.

## Retrieval

Semantic search is two-stage: a Hamming-distance pass over the 96-byte binary
vectors, then cosine rescoring of the survivors using the int8 vectors.

Recall depends on how many candidates the coarse pass keeps. Measured against
an exact float32 baseline on a synthetic corpus:

| candidate pool | 100 | 200 | 300 | 400 | 600 | 800 | 1000 |
|---|---|---|---|---|---|---|---|
| recall@10 | 0.592 | 0.736 | 0.838 | 0.882 | **0.946** | 0.956 | 0.970 |

The default is 600. The loss is in the coarse cut, not the quantisation —
end-to-end recall sits within 0.002 of the ceiling set by which candidates
survive the Hamming pass — so recall is bought with overfetch, and overfetch is
cheap: the 96-byte scan is unchanged and only the count of 768-byte rows read
grows.

These figures are from a synthetic corpus and validate the mechanism, not the
product. Recall on real embeddings over real documentation is measured
separately.

### Lexical queries are prose, not FTS5 expressions

`docs_search` quotes every term in the query as a phrase before handing it to
FTS5, so nothing in the input is parsed as syntax. Ask `what is a mutex?` or
search for `std::atomic_exchange` and both work; previously the first failed on
the question mark and the second on `:`, which is FTS5's column operator, and
both raised an error rather than returning results.

The trade is that FTS5 operators are no longer honoured. `a AND b`, `star*` and
`NEAR(...)` are searched for as literal words. That is the right default for a
tool whose caller is a language model sending prose rather than someone who has
read the FTS5 grammar. A query containing nothing searchable returns no results
rather than an error.

## Exit codes

| Code | Meaning |
|---|---|
| 0 | success (including `list` on an empty registry — that is a normal state) |
| 2 | configuration error |
| 3 | GitLab error |
| 4 | indexing failure |
| 5 | pack build, install or registry failure |
