<!-- SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial -->
<!-- Copyright (C) 2026 Binchitects -->

# Visual Knowledge (proposal for 8.14.x)

Status: **design, nothing built.** Written 2026-12-27 from a survey of the code and of the literature, three competing designs and a judge. It is a proposal: the data format and the new dependencies need the advisor review CLAUDE.md asks for before code, and every download needs the user's yes.

## Visual Knowledge: scoped reference screens that are measured, text-first in 8.14.0, then parsing and grounding

Models do not learn an app from documents you give them. The documented gains come from structure and retrieval at call time: parse the live screen into numbered elements, retrieve labelled reference screens, inject them as a legend plus a few exemplar images, answer by element ID, and zoom on small targets. So Visual Knowledge is a stored, access-controlled, searchable set of reference screens for one product and version (for example Windows 10 21H2), used automatically when a vision model receives a screenshot. 8.14.0 builds the store, the editor, text-first retrieval and the measurement harness with no new model download. 8.14.1 and 8.14.2 add parsing, marks, zoom and a grounder, each kept only if a measured A/B on a private holdout shows a gain. Release notes carry an 'unproven' section until then. Arena ships the capability, not Microsoft screenshots.

## Architecture

Storage: Postgres beside company knowledge, not in .kpack (packs have no per-user ACL and screenshots can hold secrets). A collection is a KnowledgeSource of kind visual, so it shows up in scopes as a documents source with no new SourceKinds value, and Readers/Requires, trust and verification, citations and gap reports work unchanged. Image bytes live in a new table, not chat_attachments, because that table is sealed, large and has chat retention rules. Extend FileSealingJob, StorageReport (so the 8.13.4 storage page lists it), Retention and DataRequests. Thumbnails reuse MediaJobs.Thumb.
Text projection: each item and element is also written as ordinary KnowledgeDocument and KnowledgeChunk rows (caption, OCR with word boxes, element labels, product and version), so SearchHybridAsync, Reranker and ACLs work with no change. Retrieval is text-to-image first.
Query side: the vision model in use captions the incoming screenshot with a fixed prompt, Tesseract OCR (image_to_data, word boxes) in the sandbox adds text, and caption plus OCR is the query. Hybrid search is restricted to visual items in scope.
Augmentation: a new IChatTool 'visual' plus an auto-attach hook where screenshots enter (ChatService attachments, BrowserTool.PageAsync, screen-share frames). Result is a numbered text legend ('[3] Back button, top-left') plus up to 3 reference images with numbered boxes drawn, then the live screenshot last, then the question. The prompt says references are examples of the same UI family, not the current screen. Non-vision models get the legend text only. The same retrieval is exposed over MCP (visual_search, visual_get, visual_save) so Code Arena and tools-as-code get it through the registry that 8.13.4 ships.
Later services (8.14.1 and 8.14.2), following the studio pattern (weights read-only under MODELS_DIR, load on demand, idle unload, profile-gated, own container so studio's 24g limit is not disturbed): SigLIP 2 image embeddings in a separate vector column, OmniParser v2 MIT parts as /v1/ui-parse, and a grounder served through the normal engines. The sandbox cannot host models (no GPU, no network).
Branch from the 8.13.4 tag, not main: 8.13.4 is editing core-intel-packs.tsx, core-intel-scopes.tsx, CoreIntelServer.cs, ArenaMcp/* and StorageReport.cs. New code goes in new files (src/Llm.Api/Visual/, visual-*.tsx), with small additive edits to shared files.

## Data model

One EF migration with new tables only (any NOT NULL array column on an existing table needs defaultValueSql and an upgrade test). Per-column arrays copied from knowledge should use defaultValueSql too.
- visual_collections: Id, Name, Product, Version, Locale, Description, SourceId (-> KnowledgeSource kind visual), Licence, Attribution, OwnerId, CreatedAt.
- visual_items: Id, CollectionId, DocumentId (-> KnowledgeDocument), Kind (screen | element | icon | diagram), ParentId, Title, StateLabel, Caption, OcrText, OcrBoxes jsonb, Width, Height, Bbox (normalised, for elements), Sha256 (dedup within collection), ContentType, Origin (upload | browser | screen-share | chat), Verified, VerifiedBy, VerifiedAt, CreatedAt.
- visual_blobs: Id, ItemId, Bytes (sealed at rest), Thumb, Size. Size cap per item, optional WebP re-encode.
- visual_elements: Id, ItemId, Ordinal, Label, Role (Arena's own short vocabulary mapped to UIA control-type names, no Microsoft text copied), Bbox (normalised), Text, State, Function note, Source (manual | ocr | vlm | parser | uia), Confidence, Verified.
- visual_use_log: MessageId, item ids, scores, tokens added, model. This feeds 'why was this shown' in the UI and the A/B.
- 8.14.1 adds visual_embeddings(ItemId, Model, Dim, Vec) with model and dim recorded per row and a check that refuses mixing with nomic text vectors.
Import formats: zip of images with optional COCO JSON, LabelMe JSON or a UIA dump JSON (name, controlType, boundingRectangle) as sidecars. Arena documents a small capture script users run on their own Windows machine. Later a .vkb zip (manifest, images, annotations) for sharing; .kpack with additive optional tables (images, image_annotations, detected via sqlite_master like doc_links, no PackSchemaVersion bump) only in a later release.
Benchmark side: bundle format version 2 (task images as zip entries), ScorerSpec gains 'point' and 'box'. Old Arena versions reject v2 bundles because the reader disallows unmapped members, so check and explain the version field.

## Pipeline

Ingest (8.14.0): upload PNG, JPEG or WebP (magic-byte check via Attachments.ImageType), or 'Save to visual knowledge' from a chat attachment, browser step or screen-share frame. Required licence field with a warning that Microsoft material is user-supplied and the user holds the right to use it. Dedup by SHA-256, thumbnail, downscaled working copy (long side at most 1568 px for model calls; original kept). OCR with image_to_data in the sandbox. Optional secret scan flags tokens, card-like numbers and emails for blur before the item is searchable. An installed vision model proposes a title, caption and elements (label, role, box) as proposals only, Source vlm, Verified false. OCR word boxes inside a proposed box supply its text. A human edits boxes and labels and marks Verified. Only verified items are injected by default (setting visual:verifiedOnly, default on, per collection override). Then chunks are embedded by the existing sync path.
Query: trigger is the model calling visual_search, or auto when a collection is attached to the chat or project and the turn has an image. Build query from caption plus OCR plus the user question, run hybrid search in scope, rerank if enabled, take k of 2 to 3 with one item per screen, compose legend and annotated references, place references before the live screenshot, log item ids and scores on the message. Cost control: one extra caption call per screenshot (cached by SHA for the turn), references downscaled to at most 1024 px, hard cap 3 images. Context budget uses the flat ImageWeight 3,500 per image until 8.14.1 reads real counts from the engine.
8.14.1 and 8.14.2 add: SigLIP 2 query-by-screenshot, OmniParser boxes and a set-of-marks overlay on the live screen (answer by mark ID so the model never has to emit coordinates, which avoids per-model coordinate-convention drift), a crop-and-zoom second pass for large or low-confidence targets, and a grounder for point answers whose point is checked against parsed boxes.

## UI

New Admin page 'Visual knowledge' next to knowledge.tsx, built on the table-with-groups and internal-page pattern of the 8.13.4 scopes rewrite, so UI work starts after 8.13.4 lands.
- Collections table: name, product and version, items, verified percent, licence, size, scope membership. Click opens the collection page.
- Collection page: thumbnail grid with filters (kind, verified, source), drop zone for images or a zip with sidecars, required licence and attribution fields.
- Item page: canvas annotation editor (draw, move, resize boxes; label; role dropdown from the UIA-based vocabulary; state; notes), editable caption and OCR, 'Suggest with the vision model' showing proposals as dashed boxes to accept or reject, Verify button.
- Try-it panel (this is the 8.14.0 demo): drop a screenshot, ask 'find and name the controls' or 'where is Network settings', choose with or without knowledge, and see the retrieved references, the exact legend text and both answers side by side.
- Chat: 'Save to visual knowledge' on image attachments, browser steps and screen-share frames; a chip 'Used 2 visual references' that opens them; per-chat and per-project collection toggle. Scope menu lists collections through the existing registry.
- Benchmarks page: with and without arms for the visual set.
- Storage settings (8.13.4 area): collection sizes, thumbnails and caches, cleanable.
- Docs: docs/chat.md, docs/admin.md, a new docs/visual-knowledge.md, the What's new tour entry (whats-new.tsx, guarded against VERSION), docs/PROGRESS.md.

## API and MCP

REST under /api/visual (see api_mcp field details in the design): collections, items, suggest, search, from-attachment, and in 8.14.2 parse and ground. Gateway /v1 unchanged in 8.14.0. MCP tools visual_search, visual_get, visual_save registered through the 8.14.0 registry that 8.13.4 ships, with image content mapped for MCP and tools-as-code.

## Evaluation

Rule: no claim that visual knowledge helps without a measured A/B on a holdout, same model with and without it, and a stated 'unproven' section until then. No claim from fewer than 100 items.
Main set: a private Windows 10 holdout of about 150 to 300 screenshots (Start menu, Settings, Explorer, Task Manager, dialogs, taskbar and tray, common apps), with boxes and roles from a UIA dump so ground truth is not hand-drawn. Split into a reference half (goes into the collection) and a test half (never ingested), with different windows, themes and DPI in the test half so recognition, not memorisation, is tested. Public sets are secondary: a 100 to 300 item ScreenSpot-Pro subset and a ScreenSpot subset (contamination risk). Machine-generated WinUI Gallery (MIT) fixtures may live under benchmarks-data/ labelled synthetic, as JMMLU and KMMLU are, but do not count as the headline.
Arms: raw model; plus legend only; plus exemplar images; (8.14.2) plus marks; plus zoom; plus grounder. Isolating legend and exemplars from marks is the key result because no source measured exemplar retrieval alone. Run Qwen3.8-27B first, and later the grounders, 3 runs each at temperature 0.
Metrics: point-in-box grounding accuracy, element-name recognition (multiple choice, exact scorer), screen identification top-1 and top-3, retrieval recall@1 and @3, tokens added and latency per screenshot, false-'known' rate, and harm rate (cases right at baseline and wrong with knowledge). Report per model and per set.
Harness work needed in 8.14.0: bundle format v2 with images in the zip (the 8 MB cap and 5,000-task cap mean subsets), BenchmarkRunner sending [text, image_url] content and skipping non-vision models, 'point' and 'box' scorers, a 'knowledge: collection id' arm, per-model record of coordinate convention (pixels or 0-1000) and the resize applied, update benchmarks/agents/screenspot*.yaml status and tests/deploy/test_benchmark_catalog.py.
Gate: if the net gain on the holdout is not clearly positive or the harm rate is above a set bound, ship the feature labelled experimental, like Basalt in 8.13.0.
Security tests: a visual item is invisible to people outside Readers/Requires (reuse knowledge ACL tests); a scoped chat cannot retrieve out-of-scope collections; MCP visual_search follows key scope; images are redacted in request logs (check RequestLogWriter); migration upgrade test; with no collection in scope, image handling is byte-identical to today.
Not in scope: OSWorld and WindowsAgentArena end-to-end runs (VMs, a Windows evaluation ISO, about 30 GB image).

## Models and downloads (each needs a yes)

| Model | Licence | Size | Why |
|---|---|---|---|
| Installed vision model (Qwen3.8-27B with its projector, the first chat model) | as already shipped | already installed | 8.14.0: captioning, element proposals and answering with exemplars. No new download. |
| nomic-embed-text-v1.5 (already in the embed service) | Apache-2.0 (as already shipped) | already installed | 8.14.0: text embeddings of caption, OCR and labels for retrieval. No new download. |
| Tesseract (already in the sandbox) | Apache-2.0 | already installed | 8.14.0: OCR with word boxes via image_to_data. |
| SigLIP 2 Base (google/siglip2-base, a NaFlex variant preferred for wide screens) | Apache-2.0 on the checkpoints read; confirm the exact checkpoint before download | 86M parameters, about 0.35 GB in fp32; CPU-feasible | 8.14.1, needs your yes: single-vector image and text embedding for query-by-screenshot. Kept only if recall@3 beats text-only retrieval on the holdout. |
| OmniParser v2: icon_detect_v3 (YOLOv9-E) and icon_caption (Florence-2-base finetune) | MIT for icon_detect_v3 and icon_caption; code licence unconfirmed | not stated on the pages read; small (Florence-2-base is about 0.23B parameters, about 0.5 GB in F16) | 8.14.2, needs your yes: element boxes and icon captions for marks. Use only the MIT folders. Do not use the older AGPL-3.0 icon_detect. The repo page also shows CC-BY-4.0, so check the code licence with tools/licence-check.py first, and pin the HF revision because v3 weights were once on refs/pr/37. |
| Holo1.5-7B (Hcompany, Qwen2.5-VL-7B finetune) | Apache-2.0 for the 7B only. The 3B inherits the Qwen licence (unconfirmed) and the 72B is non-commercial, so stay at 7B. | about 8B parameters, about 16 GB in BF16; quants smaller | 8.14.2, needs your yes: default GUI grounder. Authors report ScreenSpot-Pro 57.94 and ScreenSpot-v2 93.31 (self-reported). Served through the normal vLLM or llama.cpp path, GGUF quants exist. A/B against UI-Venus-Ground-7B and UI-TARS-1.5-7B (both Apache-2.0) before choosing. |
| Qwen3-VL-8B Instruct (optional baseline) | Apache-2.0 | about 9B parameters, about 18 GB BF16 | Zero-shot decider and grounder baseline for the A/B. Its coordinate convention must be measured in Arena. |
| ScreenSpot-Pro subset (100 to 300 items) and ScreenSpot subset | MIT (ScreenSpot-Pro, 3.38 GB full set); Apache-2.0 (ScreenSpot, about 602 MB) | download only a subset where possible | Public reference sets for the measurement harness. They are public, so possibly contaminated; the private Windows 10 holdout is the decisive set. |
| Not used | see why | n/a | jina-clip-v2 (CC BY-NC 4.0), DINOv3 (custom licence), ColQwen2.5 (Qwen research licence), OmniParser's AGPL icon_detect, GUI-Actor (custom pointer head, no confirmed vLLM path), ShowUI-2B (ScreenSpot-Pro 7.7), Aguvis-7B (no licence stated). |

## Milestones

- Before code: write the CLAUDE.md 5-line brief and consult the advisor on the data format, the new service pattern and the model dependencies. Confirm 8.13.4 has landed and branch from its tag. Get download approvals per item.
- 8.14.0 (showable, no new model): collections table and internal pages on the 8.13.4 pattern; upload and zip import with COCO, LabelMe and UIA sidecars; OCR with word boxes; one-click vision-model proposals; box editor and verify; text retrieval through existing chunks and ACLs; exemplar-plus-legend injection in chat and the browser agent, with legend-only fallback for non-vision models; visual_search, visual_get and visual_save over MCP so Code Arena gets them; 'Save to visual knowledge'; scopes, sealing, retention and storage-report entries; migration with upgrade test; Try-it A/B panel; benchmark bundle v2 with images, point scorer and knowledge arm; first measured number on the private holdout, reported honestly even if small; docs, What's new tour, docs/PROGRESS.md. Demo: upload 10 of your own Windows 10 screenshots, ask a vision model to find and name controls on a new one, compare with and without knowledge.
- 8.14.1 (image embeddings and honest cost): SigLIP 2 Base as a small service in the studio pattern, second vector column with model and dim recorded, query by screenshot or crop, kept only if recall@3 improves over text-only. Read real image token counts from the engine and replace the flat ImageWeight 3,500 per model; add per-model image limits and a downscale step. Published ScreenSpot subset results in the benchmark catalog.
- 8.14.2 (parsing and grounding): OmniParser v2 MIT parts as /v1/ui-parse, numbered-mark overlay of the live screen in the browser tool and screen-share path with answer-by-ID, crop-and-zoom second pass, Holo1.5-7B as grounder with A/B against UI-Venus-Ground-7B and UI-TARS-1.5-7B, per-model coordinate-convention table, POST /parse and /ground, optional gateway field arena_visual. Measured on the holdout and a ScreenSpot-Pro subset.
- 8.14.3 (only if the numbers justify it): portable .vkb export and import, additive optional .kpack tables for shareable visual packs (no PackSchemaVersion bump), transition graph of screens, click-by-mark in the browser agent with safety rules, a capture script for UIA ground truth from a Windows host, and MIT Fluent UI System Icons plus WinUI Gallery generated screens as the only bundled reference material.
- Release rule: each milestone ships as its own 8.14.x as soon as it is ready, after an advisor review per CLAUDE.md; docs/PROGRESS.md is updated after each.

## Risks

- Unproven benefit. No source isolated the gain of annotated reference screenshots for grounding. The measured evidence is for parsing, marks, crop search and retrieved app knowledge in agents (mostly mobile or web, and author-reported). 8.14.0 may show little or no gain. Report the measured delta and an 'unproven' section; the demo must not outrun the numbers.
- Overlap with 8.13.4 (scopes UI, pack upload, MCP exposure, storage page) on core-intel-packs.tsx, core-intel-scopes.tsx, CoreIntelServer.cs, ArenaMcp/* and StorageReport.cs. Branch from its tag and keep edits additive.
- Misleading references: a stale or wrong reference (Windows 10 versus 11, theme, DPI, language) can lower accuracy (UI-Evol finding). Mitigate with product, version and locale on every item, verified-only injection by default, unverified items labelled in the legend, and a harm-rate gate.
- Box quality: general vision models and Tesseract give weak boxes on dense desktop screens, so auto proposals can be wrong. The editor and verify step carry this in 8.14.0; OmniParser helps in 8.14.2. Coordinate conventions and engine-side resizing differ per model and can fake or hide gains unless recorded per model.
- Context cost: the flat ImageWeight of 3,500 per image is wrong for dynamic-resolution models, and 3 references plus the live screenshot can reach about 14,000 tokens or more. Mitigate with the cap of 3, downscale to 1024 px, legend-only for small models, and real counts in 8.14.1. Images are currently passed through with no size limit.
- Licence and copyright. Windows screenshots and Microsoft Learn text are Microsoft material (Learn terms are personal, non-commercial; Segoe fonts may not be shipped). Arena bundles none of it: user-supplied with a licence field and warning; the only bundled material is Arena's own role vocabulary plus MIT Fluent icons and WinUI Gallery output. OS-Atlas, Rico, WebUI and similar datasets have mixed or unconfirmed terms and stay user-supplied. Unconfirmed: the OmniParser code licence, Holo1.5-3B wording, per-checkpoint SigLIP licence, OSWorld-G. Check with tools/licence-check.py and update THIRD-PARTY-NOTICES.md before any download is used. AGPL icon_detect must not be used.
- Privacy: screenshots hold secrets and personal data. Keep them in Postgres with Readers/Requires, sealed at rest, with retention, data-subject export and storage-report entries. Never in a shared pack by default. Redact data: images in request logs. OCR text of a sensitive screenshot is searchable, so add a secret scan and blur step before indexing.
- Storage: image bytes in Postgres grow the database, and disk is already tight on the live host (no offline bundle for 8.11). Cap size per item, thumbnails, optional WebP, show in storage settings and cleanup.
- Benchmark format: the reader rejects unknown members, so v2 bundles break older Arena versions; the 8 MB and 5,000-task caps force subsets. Public ScreenSpot screens may be in model training data, so only the private holdout decides.
- Not inspected: the Code Arena Rust repo (how it consumes MCP tools and its VM tool), GPU headroom on the 3x H200 host, the exact shape of 8.13.4's registry and upload component, and Build.cs, Commands.cs and Jobs.cs in CoreIntel. Image embeddings of flat repetitive UI patches may match poorly; there is no GUI-specific evaluation of SigLIP or DINOv2, so measure before committing.
- Process: CLAUDE.md requires an advisor consultation before committing to the data format and new dependencies, and again before each milestone is called done. This has not been done yet.

## Decisions for the user

- Approve or decline each download separately: SigLIP 2 Base (8.14.1, about 0.35 GB), OmniParser v2 MIT parts (8.14.2, small), Holo1.5-7B (8.14.2, about 16 GB, Apache-2.0), and ScreenSpot-Pro or ScreenSpot subsets. None is needed for 8.14.0.
- Confirm no Microsoft screenshots or Learn text are bundled, and that users supply their own with a licence field.
- Say who supplies the Windows 10 holdout and UIA dump, since the honest measurement depends on it.
- Confirm that 8.14.0 starts after 8.13.4 lands and branches from its tag.
- Confirm the benchmark bundle format bump (v2), which makes older Arena versions reject new bundles.
- Decide verified-only injection (recommended) versus allowing unverified AI proposals.
- Decide the release gate: ship as experimental if the measured gain on the holdout is not clearly positive.

## How the three designs were scored

Scores out of 5 (fit / feasibility / licence safety / measurability / showable in one release).

Design 1, MVP-first exemplar retrieval: 3 / 5 / 4 / 4 / 5 = 21.
- It needs no new model, so 8.14.0 can ship and demo without waiting on a download.
- Weak on "see better". It retrieves by caption and OCR text only, and box quality on dense Windows screens depends on a human editor.
- Its evaluation plan is sound: a private holdout split into reference and test halves, ground truth from a UIA dump, point and box scorers.

Design 2, accuracy-first screen parsing: 5 / 2 / 3 / 4 / 3 = 17.
- Best fit to "detect and recognise better": parse the screen, number the elements, answer by ID, then zoom.
- Too much for one release. It adds a new GPU service (OmniParser plus Florence-2 in PyTorch), a 16 GB grounder, a UIA importer and three downloads, and the demo depends on all of them.
- The OmniParser code licence is unconfirmed.
- Its strongest evidence is for parsing and zoom, not retrieval. The gain from reference exemplars is explicitly unproven.

Design 3, VKB platform: 4 / 3 / 4 / 5 / 3 = 19.
- Most complete object model: a scopes kind, transitions, a usage log, a portable .vkb format, and a harm-rate gate with an "experimental" fallback.
- Too big for one release: new scopes kind, new permission, transition graph and click-by-mark together.
- Keep its harm-rate gate, .vkb idea and usage log.

Synthesis: Design 1 as the 8.14.0 scope, Design 2's order of work (parse, marks, answer by ID, zoom, grounder) as 8.14.1 and 8.14.2, and Design 3's release gate and portability later. Main caveat: none of the evidence isolates the gain from retrieved reference screens. The measured evidence is for parsing, marks and crop search.
