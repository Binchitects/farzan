# Working hours of models (v8.14)

Asked 2026-12: "working hours to disable model out of working hour (I want to set working hour to empty GPU) and no
model out of its working hour must be loaded".

Outside its hours a model is unloaded, nothing loads it, and requests for it are refused with the hours and the next
opening. At opening it loads again.

## Not the same as the hours there already

`model_windows` (`/api/admin/model-hours`, v5) chooses which models are **kept loaded**, and which one new chats use, by
the hour. It refuses nothing. It stays, and its card is renamed **Kept loaded by the hour**. Closed hours win over
everything that loads or keeps a model: those windows, pinned models, the default, the model for small steps, an admin's
Load.

## Database

One migration, `ModelSchedules`: two new tables, no change to an existing one (so no `defaultValueSql` is owed on rows
already there).

`model_schedules`

| Column | Type | Meaning |
|---|---|---|
| `Id` | uuid, key | |
| `Name` | varchar(100), unique | shown in errors and the audit log; for a group, the group's name |
| `Enabled` | bool | off: as if the schedule were not there |
| `Scope` | varchar(10) | `model`, `group` or `all` |
| `Models` | text[] | model names: one for `model`, one or more for `group`, none for `all` |
| `TimeZone` | varchar(100), null | IANA name; null: the setting `ModelHours:TimeZone` |
| `Windows` | jsonb | `[{days:[1..7], start:"08:00", end:"18:00"}]`; none: always closed |
| `Holidays` | date[] | dates on which no window starts |
| `PrewarmMinutes` | int, 0 to 240, default 0 | a deliberate exception: loaded this long **before** opening, requests still refused |
| `FinishMinutes` | int, 0 to 60, default 0 | a deliberate exception: answers under way at closing may take this long to end, the model still loaded |
| `LoadAtOpen` | bool, default true | what closing unloaded loads again at opening |
| `CreatedAt`, `UpdatedAt` | timestamptz | |

`model_closures`: `Model` varchar(200) key, `ClosedAt` timestamptz. A row is a model that closing unloaded and that is owed
a load at opening. It is in the database so that a restart at night does not lose it.

There are no model groups in the app today (groups are people's), so a group is a schedule with a list of models. Names
are not foreign keys, as in `model_windows`; removing a model takes it out of both tables.

## Which schedule applies

The most specific enabled one: the model's own, else its group's, else the one for all, else none (always open). It
applies whole, never merged with a wider one. A model may be in one group and have one schedule of its own, and there is
one for all; a save that breaks this is refused (409). To except a model from its group, give it a schedule of its own
with all-day windows.

A name covers every copy of the model, on this stack's engines and on other servers.

## When it is open

- Windows are wall-clock times in the schedule's zone. Days are ISO, Monday 1, and are the days a window **starts** on.
  An end before the start runs past midnight; the same start and end is the whole day. Windows that touch or overlap are
  one.
- A holiday stops the windows that start on it. A night window that started the evening before still ends the next
  morning.
- Clock changes: a window is one span of real time from its start to its end. A start or end the clock skips is the
  moment of the change. Of a time that comes twice, a start is the first and an end is the second, so a window is never
  cut in two.
- An unknown zone is refused when saved; one the machine no longer knows falls back to UTC, and the page says so.

It is worked out at each request from the clock, not from the watcher's last round, so nothing slips through in the
seconds after closing.

## From closing to opening

| Moment | State | Requests | GPU |
|---|---|---|---|
| In hours | `open` | answered | as ever |
| Closing | `closed` | new ones refused at once; answers under way are cut | unloaded at the watcher's next round (10 s at most). Only with `FinishMinutes` set, a model still answering is unloaded when idle, or when the minutes are over |
| Closed | `closed` | refused | empty of it; one found loaded (engine started again, loaded by hand on the engine) is unloaded at the next round |
| `PrewarmMinutes` before opening | `warming` | still refused | may load; what closing unloaded does |
| Opening | `open` | answered | without prewarming, what closing unloaded loads now, where there is room |

- Nothing is queued until opening. Chats, agents, benchmarks, load tests and scheduled runs get the refusal and fail with
  its words; a load test or benchmark under way at closing ends.
- At opening a model loads through the app's usual room-making, which never pushes out a kept model. Without room it is
  tried for an hour, then loads when asked for. Pinned models come back as pinned models do.
- An admin's Unload while it is closed takes away the load owed. Loading it is refused (409); change the hours instead.
- A schedule changed, switched off or removed acts at once, on every replica.
- A model moving to another engine while closed moves without being loaded, and loads at opening.
- A fallback the admin set for the model (Admin → Models) answers in its place only when it is open itself (not closed by
  its own, its group's or everyone's schedule). Otherwise the request is refused.

## Where it is stopped

1. **Requests**, before anything is sent: `Admission`, `EngineRoute.TakeAsync`, and `ModelGateway` (chat, media and the
   tokenizer calls) as the last line. This matters most for llama.cpp, whose router loads any model a request names. Another
   server's model is stopped only here: the app cannot unload it, and the page says so.
2. **Engines**: `LoadAsync` and waking, inside each `IEngineBackend`, whoever calls.
3. **Files**: `/presets/closed`, which `router.sh` leaves out of the models it loads when llama-server starts. The other
   engines start only what their desired state lists, and closing takes the model out of it.
4. **Media**: picture, video and speech models (`MediaControl`, `GpuShare`), the studio's music, voice, cutout and 3D.
   The studio ends the piece it is making first. Its segmenter and the speaker diarizer run on the CPU and have no
   schedule. A media model that was loaded on request is not loaded at opening, only a kept one.
5. **Straight to the engine**: the load test's engine target.
6. **The app's own model servers**: the embedder, the reranker and Laya. Any of them can have a schedule by its name
   (`nomic-embed-text`, `bge-reranker-v2-m3`, `laya`). The app's calls stop, and the error says which job is blocked
   ("Blocked until then: …", searching and indexing knowledge for the embedder). A schedule for every model takes them in. `small.sh`, which runs the embedder and the reranker, reads
   `/presets/closed` too and stops its llama-server while its model is closed, so core-intel, which asks the embedder
   itself, cannot use it either. Laya runs on the CPU only: its requests are refused, and it stays in RAM.

The page warns when a schedule takes in a model the app itself depends on: the embedder, the reranker, Laya, the model for
small steps (titles, summaries, routing) and the one new chats start on.

If the app itself is down at closing, the models stay loaded until it is back.

## Refusal

503, `Retry-After` in seconds to the opening (left out when there is none), `x-arena-opens-at` (ISO 8601, UTC) and
`x-should-retry: false`, which OpenAI's and Anthropic's clients read so that they do not ask again at once. OpenAI's shape:

```json
{"error": {"message": "qwen is outside its working hours (Office: Mon-Fri 08:00-18:00, Europe/Berlin). It opens Mon 2027-01-04 08:00.",
           "type": "model_out_of_hours", "code": "503"}}
```

Anthropic's and the Responses API get their own shapes, as for other refusals.

## API

Under `/api/admin/working-hours`; reading needs `models.read`, changing `models.hours` (both there already).

- `GET` → `{timeZone, problem, now, schedules: [Schedule], models: [{name, source, blockedOnly, schedule, scope,
  hours, neededFor}]}` (`source`: engine, remote, media, studio or app; `neededFor`: the app's own work that waits while it is closed)
- `POST`, `PATCH /{id}`, `DELETE /{id}` with `{name, enabled, scope, models, timeZone, windows, holidays, prewarmMinutes,
  finishMinutes, loadAtOpen}`; in a PATCH what is left out stays, and `timeZone: ""` means the setting's.

`hours` is the same everywhere (this API, `/api/admin/models` rows, `/v1/models` and `/v1/model/info` as `working_hours`);
a model without a schedule has none:

```json
{"state": "open | warming | closed", "schedule": "Office", "time_zone": "Europe/Berlin", "windows": "Mon-Fri 08:00-18:00",
 "opens_at": "2027-01-04T07:00:00Z", "closes_at": null, "blocked_only": false}
```

`blocked_only`: every copy is on another server, so closing blocks requests but frees no GPU of ours. In `/v1/models`,
`status` is `closed` outside hours.

Prometheus: `arena_model_open{model}` (1 or 0), `arena_model_next_change_timestamp_seconds{model}`, and
`arena_gateway_refused_total{reason="out_of_hours"}`; a panel on the Hardware dashboard.

## Audit

`model.schedule_add`, `model.schedule_update`, `model.schedule_remove`; `model.closed` for each unload and `model.opened` for
each load at opening. `model.refused_closed` for refusals: the first for a model, then at most one every ten minutes with
how many there were, since each entry takes the audit chain's lock. Every refused API request is in the gateway's ledger
all the same.
