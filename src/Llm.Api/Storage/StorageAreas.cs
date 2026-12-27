// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Text.Json.Nodes;
using Branding;

namespace Llm.Api.Storage;

/// <summary>How long an area keeps what it holds: the rule in words, and the setting that changes it (null: it is not one).</summary>
public sealed record AreaKeep(string Rule, string? Setting = null);

/// <summary>
/// A place the stack's data grows in. <paramref name="Bytes"/> is null where the app cannot measure it (it does not mount it, or the
/// owning service did not say): <paramref name="Note"/> then says where to look. <paramref name="Cleanups"/>: the clean-ups of
/// this page that take from it; <paramref name="Command"/>: what to run on the host where the app may not (or cannot) remove it.
/// </summary>
public sealed record StorageArea(string Id, string Title, string Holds, string Where, long? Bytes, long? Files, string? Note, AreaKeep Keep,
    IReadOnlyList<string> Cleanups, string? Command = null);

/// <summary>
/// Everything that grows, as one list on the storage page: each place with what it holds, where it is, how much it takes, how long it
/// keeps it and which clean-up takes from it. Built from what the report measured and from the folders the app mounts; a test
/// keeps the compose file's volumes and this list in step, so a volume added without a line here is noticed.
/// </summary>
public static class StorageAreas
{
    /// <summary>
    /// The compose volumes that are not storage areas of their own, with why: configuration, sockets, memory (tmpfs) and what other
    /// areas already measure. A volume in compose.yml is here or in <see cref="Hosted"/> or in <see cref="Ids"/>.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> Exempt = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["acme"] = "certificates: a few kilobytes",
        ["engine"] = "the engine's configuration (presets, keep list, targets): kilobytes",
        ["directory"] = "the directory's users file: kilobytes",
        ["audit"] = "the audit log's anchors, one line a day: never cleaned",
        ["code-arena-signature"] = "Code Arena's signing certificate: kilobytes",
        ["power-limits"] = "the power limits' file: kilobytes",
        ["media-status"] = "memory (tmpfs)",
        ["vllm-status"] = "memory (tmpfs)",
        ["valkey"] = "the token cache's remote store: memory with a small snapshot, sized by Valkey",
        ["alertmanager"] = "silences and notifications: kilobytes",
        ["laya"] = "what triage has learnt: megabytes, not cleaned (it is Laya's memory)",
    };

    /// <summary>The volumes the app cannot see, with where they are on the host and what to run there.</summary>
    public static readonly IReadOnlyList<(string Volume, string Title, string Holds, string Command)> Hosted =
    [
        ("strata-data", "Strata's prepared models", "Models prepared for Strata's engine from the library's files, kept so a model starts without preparing.", "du -sh $DATA_DIR/strata-data; remove the folder of a model Strata no longer serves, with the stack stopped for it"),
        ("ollama-data", "Ollama's copies of models", "Each Ollama model's own copy of a GGUF file of the library.", "du -sh $DATA_DIR/ollama-data; docker exec ollama ollama rm MODEL"),
        ("freetoken-cache", "FreeToken's compiled kernels", "Kernels compiled as they are first used on the GPU, kept so a model starts without compiling.", "du -sh $DATA_DIR/freetoken-cache; safe to empty: they are compiled again"),
        ("basalt-data", "Basalt's model packs", "The .basalt packs of the model library on one Blackwell GPU.", "du -sh $DATA_DIR/basalt-data"),
        ("audio", "The speech server's models", "Fetched from Hugging Face by the speech server itself.", "du -sh $DATA_DIR/audio"),
        ("postgres", "The database", "Measured under Databases above, not as a folder.", "./arenactl backup; see Databases above"),
        ("core-intel", "The code index's folders", "Measured by the code index itself (its own line above).", "see the code index's line above"),
        ("prometheus", "Metrics", "Measured under Metrics above.", "see Metrics above"),
        ("loki", "Logs", "Measured under Logs above.", "see Logs above"),
    ];

    /// <summary>The ids of the areas the report builds, for the test that keeps the list complete.</summary>
    public static readonly IReadOnlyList<string> Ids =
    [
        "chat-files", "model-library", "kv-llamacpp", "kv-vllm", "jobs", "plugin-runtime", "code-arena", "core-intel", "backups", "databases", "logs", "metrics",
    ];

    private static long? Sum(params long?[] parts) => parts.All(p => p is null) ? null : parts.Sum(p => p ?? 0);

    /// <summary>The areas of one page: from what it measured, and the folders the app mounts.</summary>
    public static IReadOnlyList<StorageArea> Build(StoragePlaces places, StorageOptions o, Models.EngineOptions engine, Retention.RetentionOptions retention,
        long? filesBytes, LibraryReport? library, JsonObject coreIntelNode, BackupReport backups, long? databasesBytes, long? logsBytes, long? metricsBytes,
        Func<string, bool> exists, Func<string, long?> measure)
    {
        var areas = new List<StorageArea>();
        void Add(StorageArea a) => areas.Add(a);
        long? Folder(string dir) => exists(dir) ? measure(dir) : null;
        string Missing(string env, string dir) => $"Not measured: {dir} is not mounted in the app ({env}).";

        Add(new("chat-files", "Chats' files, and what the tools made", "What people uploaded, and the pictures, videos and speech the tools made, with the chats' words: in the database.",
            "The database (chat_attachments, chat_messages)", filesBytes, null, null,
            new(retention.Days is > 0 ? $"Deleted {retention.Days} days after the chat's last message; files in no chat after {o.UnusedFileDays} days by the clean-up" : "Kept forever; files in no chat go by the clean-up", "Retention:Days"),
            ["deleted-chats", "unused-files", "old-media"]));
        Add(new("model-library", "The model library", "Every model file and snapshot, and downloads cut short.", places.LibraryDir, library?.Bytes, library?.Files.Count, library is null ? "Not measured." : null,
            new("Kept until an admin removes it (Admin → Models → On disk); a download's part is a leftover when no download resumes it"), ["unused-models", "disk-orphans"]));
        var kvLlama = Folder(o.KvLlamaDir);
        Add(new("kv-llamacpp", "Conversations' caches (llama.cpp)", "What a conversation's slot held when it went to another: read back when it returns, so the engine reads only what is new.",
            "KV_CACHE_DIR (the engine's NVMe), /kvcache in the engine", kvLlama, kvLlama is null ? null : places.KvFiles(o.KvLlamaDir, null, "*.bin").Count, kvLlama is null ? Missing("KV_CACHE_DIR", o.KvLlamaDir) : null,
            new($"At most {(engine.KvCacheGb > 0 ? $"{engine.KvCacheGb} GB" : "no disk")}, {(engine.KvCacheDays > 0 ? $"unused for {engine.KvCacheDays} days at most" : "for ever by age")}; the engine's script keeps to it every ten minutes", "Engine:KvCacheGb, Engine:KvCacheDays"),
            ["kv-cache"]));
        var kvVllm = Folder(o.KvVllmDir);
        Add(new("kv-vllm", "Models' KV tier (vLLM, LMCache)", "A model's token cache on disk (its KV tier: Models → Edit), kept across restarts.",
            "KVCACHE_DIR (the engine's NVMe), /kvcache in the engine", kvVllm, kvVllm is null ? null : places.KvFiles(o.KvVllmDir, null).Count, kvVllm is null ? Missing("KVCACHE_DIR", o.KvVllmDir) : null,
            new("Each model's own size (Models → Edit → KV tier, disk GB): LMCache evicts within it. There is no age limit"), [],
            "Stop the model in Admin → Models, then remove its folder: rm -rf $KVCACHE_DIR/<model>"));
        var jobDirs = places.JobDirs;
        long? jobs = Sum([.. jobDirs.Select(j => Folder(j.Dir))]);
        Add(new("jobs", "Tool jobs", "The Python sandbox's, the 3D sandbox's and the proof checker's jobs: what waits, what they answered.",
            string.Join(", ", jobDirs.Select(j => j.Dir)), jobs, null, null,
            new($"A job left for over {StoragePlaces.JobLeftAfter.TotalHours:0.#} hour is a leftover; the clean-up removes it"), ["disk-orphans"]));
        Add(new("plugin-runtime", "Plugins' runtime", "The plugin runtime's folder: its socket and what the plugins keep in it.", "/plugin-runtime", Folder("/plugin-runtime"), null, null,
            new("Kept while the plugin is installed"), []));
        Add(new("code-arena", "Code Arena's files", "The updates Code Arena's clients fetch, and their signatures.", "/code-arena", Folder("/code-arena"), null, null,
            new("Kept until an admin removes a release (Admin → Code Arena)"), []));
        var coreBytes = coreIntelNode["report"] is JsonObject r
            ? Sum(r["index_bytes"]?.GetValue<long>(), r["mirrors_bytes"]?.GetValue<long>(), r["trees_bytes"]?.GetValue<long>(), r["packs_bytes"]?.GetValue<long>(), r["other_bytes"]?.GetValue<long>())
            : null;
        Add(new("core-intel", $"{Brand.CoreIntel}'s data", "Its code index, the mirrors of the repositories it reads, their checked-out trees, its knowledge packs (and packs uploaded and not yet applied: kept a day).",
            "core-intel's data folder", coreBytes, null, coreIntelNode["problem"]?.ToString() ?? (coreIntelNode["configured"]?.GetValue<bool>() == false ? "Not set up." : null),
            new("Repositories not indexed any more are dropped by its schedule (Admin → Core Intel); a pack stays until removed (Admin → Packs)"), []));
        Add(new("backups", "Backups", "Each backup of ./arenactl backup, with every secret of the stack.", backups.Dir, backups.State == "ok" ? backups.Bytes : null, backups.Backups.Count,
            backups.State == "ok" ? null : $"Not measured: the backups folder is {backups.State}.",
            new($"The newest {o.BackupsKept} are kept after each good backup (BACKUP_KEEP in .env)", "Storage:BackupsKept"), ["old-backups"]));
        Add(new("databases", "The databases", "Everything people made: chats, memories, knowledge, the audit log, the ledger.", "Postgres", databasesBytes, null, null,
            new("Each table by its own rule: see the rules below, and Settings → Data retention", "Retention:*"), []));
        Add(new("logs", "The services' logs", "What every container wrote.", "Loki", logsBytes, null, logsBytes is null ? "Not measured." : null, new("Loki's retention_period (config/loki.yml)"), []));
        Add(new("metrics", "Metrics", "Prometheus's samples.", "Prometheus", metricsBytes, null, metricsBytes is null ? "Not measured." : null, new("Prometheus's retention flags (config)"), []));
        foreach (var (volume, title, holds, command) in Hosted.Where(h => h.Volume is "strata-data" or "ollama-data" or "freetoken-cache" or "basalt-data" or "audio"))
        {
            Add(new($"host:{volume}", title, holds, $"$DATA_DIR/{volume} on the host", null, null, "Not measured: the app does not mount it.", new("Kept until removed on the host"), [], command));
        }
        Add(new("host:docker", "Docker's images and build cache", "Images of the stack, and what builds left.", "Docker's own disk", null, null, "Not measured: the app never has Docker's socket.",
            new("Kept until pruned on the host"), [], "docker system df -v   (an image the stack uses is listed in ./arenactl images; do not prune before an upgrade)"));
        return areas;
    }
}
