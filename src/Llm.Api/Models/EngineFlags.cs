// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Llm.Core.Models;

namespace Llm.Api.Models;

/// <summary>One flag of an engine, as the engine's own help describes it (tools/engine-flags.py makes the catalogs).</summary>
public sealed record EngineFlag(string Name, string[] Aliases, string? Value, string Kind, string[] Choices, string? Default, string? Env, string Group, string Help)
{
    /// <summary>Whether it takes a value (a switch does not).</summary>
    public bool TakesValue => Kind != "switch";
}

/// <summary>An engine's flags: the release they were read from and each one.</summary>
public sealed record EngineFlagCatalog(string Kind, string Version, IReadOnlyList<EngineFlag> Flags);

/// <summary>
/// Every flag of every engine an admin may set on a model (Admin → Models → a model → Advanced): the engine's own flags,
/// from its help (<c>Models/engine-flags/*.json</c>), less the ones Arena sets itself from the model's fields or owns (the
/// host, port and key, the model's path, the GPUs): those are shown, locked, with what sets them. One line per flag,
/// <c>--flag value</c> (<c>--flag=value</c> and <c>flag = value</c> too); a flag the engine does not know, a locked one, a value
/// of the wrong kind, a flag twice, are refused with why, as they would stop the engine or be overruled by the app.
/// </summary>
public static partial class EngineFlags
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static readonly Lazy<IReadOnlyDictionary<string, EngineFlagCatalog>> Catalogs = new(() =>
    {
        var all = new Dictionary<string, EngineFlagCatalog>(StringComparer.Ordinal);
        var assembly = typeof(EngineFlags).Assembly;
        foreach (var name in assembly.GetManifestResourceNames().Where(n => n.StartsWith("engine-flags/", StringComparison.Ordinal) && n.EndsWith(".json", StringComparison.Ordinal)))
        {
            using var stream = assembly.GetManifestResourceStream(name)!;
            var catalog = JsonSerializer.Deserialize<EngineFlagCatalog>(stream, Json)!;
            all[catalog.Kind] = catalog;
        }
        return all;
    });

    /// <summary>The kinds with a catalog: the engines (<see cref="EngineKinds"/>, Ollama's environment too) and the picture servers ("sdcpp").</summary>
    public static IReadOnlyCollection<string> Kinds => [.. Catalogs.Value.Keys.Order(StringComparer.Ordinal)];

    public static EngineFlagCatalog? Of(string kind) => Catalogs.Value.GetValueOrDefault(Normal(kind));

    /// <summary>The catalog's kind of an engine kind (EngineKinds' "llamacpp", "vllm", ...).</summary>
    private static string Normal(string kind) => kind.ToLowerInvariant();

    /// <summary>Flags the app sets itself or owns, by engine: name → what sets it. Also all its aliases.</summary>
    private static readonly Dictionary<string, Dictionary<string, string>> LockedBy = new(StringComparer.Ordinal)
    {
        [EngineKinds.Vllm] = Locks(
            L("the model's file", "--model"), L("the engine", "--host", "--port", "--api-key", "--served-model-name", "--ssl-keyfile", "--ssl-certfile", "--config", "--headless"),
            L("its GPUs", "--tensor-parallel-size", "-tp", "--data-parallel-size", "-dp", "--pipeline-parallel-size", "-pp"),
            L("Context per person", "--max-model-len"), L("People at once", "--max-num-seqs"), L("Share of each GPU", "--gpu-memory-utilization"),
            L("Token cache", "--kv-cache-dtype"), L("the priority the chat's answers go by", "--scheduling-policy"), L("prefix caching", "--enable-prefix-caching", "--no-enable-prefix-caching"),
            L("counting what the cache served", "--enable-prompt-tokens-details", "--disable-prompt-tokens-details"),
            L("Quantisation", "--quantization", "-q"), L("May sleep", "--enable-sleep-mode"), L("Stretch the context", "--hf-overrides"),
            L("Tool calls parser", "--enable-auto-tool-choice", "--tool-call-parser"), L("Reasoning parser", "--reasoning-parser"),
            L("Speculative decoding", "--speculative-config"), L("Cache beyond the GPU", "--kv-transfer-config"),
            L("its sampling and longest answer", "--override-generation-config")),
        [EngineKinds.Sglang] = Locks(
            L("the model's file", "--model-path", "--model"), L("the engine", "--host", "--port", "--api-key", "--admin-api-key", "--served-model-name", "--ssl-keyfile", "--ssl-certfile", "--ssl-ca-certs"),
            L("its GPUs", "--tp-size", "--tp", "--tensor-parallel-size", "--dp-size", "--dp", "--data-parallel-size", "--pp-size", "--pipeline-parallel-size", "--base-gpu-id", "--gpu-id-step"),
            L("Context per person", "--context-length"), L("People at once", "--max-running-requests"), L("Share of each GPU", "--mem-fraction-static"),
            L("Token cache", "--kv-cache-dtype"), L("its metrics", "--enable-metrics"), L("counting what the cache served", "--enable-cache-report"), L("the priority the chat's answers go by", "--enable-priority-scheduling", "--schedule-low-priority-values-first", "--default-priority-value"),
            L("Quantisation", "--quantization"), L("May sleep", "--enable-memory-saver"), L("Stretch the context", "--json-model-override-args"),
            L("Tool calls parser", "--tool-call-parser"), L("Reasoning parser", "--reasoning-parser"),
            L("Speculative decoding", "--speculative-algorithm", "--speculative-num-steps", "--speculative-eagle-topk", "--speculative-num-draft-tokens", "--speculative-draft-model-path"),
            L("Cache beyond the GPU", "--enable-hierarchical-cache", "--hicache-size"), L("its default sampling", "--preferred-sampling-params")),
        [EngineKinds.Lmdeploy] = Locks(
            L("the model's file", "--model-path"), L("the engine", "--server-name", "--server-port", "--api-keys", "--model-name", "--ssl"),
            L("its GPUs", "--tp", "--dp", "--ep", "--device"), L("Context per person", "--session-len"), L("People at once", "--max-batch-size"),
            L("Share of each GPU", "--cache-max-entry-count"), L("prefix caching", "--enable-prefix-caching"), L("Token cache", "--quant-policy"),
            L("Stretch the context", "--rope-scaling-factor"), L("Tool calls parser", "--tool-call-parser"), L("Reasoning parser", "--reasoning-parser")),
        [EngineKinds.FreeToken] = Locks(
            L("the model's file", "--model-path", "--model"), L("the engine", "--host", "--port", "--api-key"), L("its GPU", "--gpu", "--tensor-parallel-size"),
            L("Context per person", "--max-seq-len-override"), L("People at once", "--max-running-requests"), L("Share of each GPU", "--memory-ratio"),
            L("Token cache", "--kv-cache-dtype"), L("Stretch the context", "--hf-overrides"), L("counting what the cache served", "--enable-cache-report")),
        [EngineKinds.Strata] = Locks(
            L("the model's file", "--model-path", "--model", "--family", "--preset", "--custom-label", "--engine-path", "--pack-path"),
            L("the engine", "--listen", "--port", "--api-key", "--api-key-env", "--new-key", "--no-api-key", "--show-key", "--access", "--open", "--no-tui", "--yes", "--plan",
                "--feed", "--output", "--list-presets", "--delete-preset", "--save-preset", "--status", "--stop", "--restart", "--retune", "--data-dir", "--move-data"),
            L("its GPUs", "--gpu", "--backend", "--gpu-roles"), L("Context per person", "--context"), L("People at once", "--parallel"), L("Token cache", "--kv")),
        [EngineKinds.Ollama] = Locks(
            L("the engine", "OLLAMA_HOST", "OLLAMA_MODELS", "OLLAMA_NO_CLOUD", "OLLAMA_ORIGINS", "OLLAMA_LLM_LIBRARY"),
            L("Context per person", "OLLAMA_CONTEXT_LENGTH"), L("People at once", "OLLAMA_NUM_PARALLEL"), L("Token cache", "OLLAMA_KV_CACHE_TYPE", "OLLAMA_FLASH_ATTENTION")),
    };

    private static (string By, string[] Names) L(string by, params string[] names) => (by, names);

    private static Dictionary<string, string> Locks(params (string By, string[] Names)[] sets) =>
        sets.SelectMany(s => s.Names.Select(n => (n, s.By))).ToDictionary(x => x.n, x => x.By, StringComparer.Ordinal);

    /// <summary>What sets a flag itself (the model's field, or the engine's owner), or null when an admin may.</summary>
    public static string? LockedByField(string kind, string flag) =>
        kind == "sdcpp"
            // The picture servers' options an admin may add are the list the app curated: the others read or write files, listen, or reach other machines.
            ? MediaModelEndpoints.Managed.TryGetValue(flag, out var field) ? field
                : flag.StartsWith("--", StringComparison.Ordinal) && !MediaModelEndpoints.ExtraOptions.Contains(flag) ? "the app (its files, where it listens and what it reaches)" : null
            : LockedBy.TryGetValue(kind, out var set) && set.TryGetValue(flag, out var by) ? by : null;

    /// <summary>What sets a flag (by its name or an alias): the picture servers' by the name alone, as their list is of names.</summary>
    private static string? Locked(string kind, EngineFlag flag) =>
        kind == "sdcpp" ? LockedByField(kind, flag.Name) : new[] { flag.Name }.Concat(flag.Aliases).Select(n => LockedByField(kind, n)).FirstOrDefault(x => x is not null);

    /// <summary>A catalog's flags with what locks each (null: free), for the form.</summary>
    public static IEnumerable<(EngineFlag Flag, string? LockedByField)> Listing(string kind)
    {
        var catalog = Of(kind);
        if (catalog is null)
        {
            yield break;
        }
        foreach (var f in catalog.Flags)
        {
            yield return (f, Locked(Normal(kind), f));
        }
    }

    /// <summary>A line: "--flag value", "--flag=value" or "flag = value" (and "# a comment").</summary>
    [GeneratedRegex(@"^(-{0,2})([A-Za-z0-9][A-Za-z0-9_.-]*)(?:\s*=\s*|\s+)?(.*)$")]
    private static partial Regex Line();

    /// <summary>Why these lines cannot be used on this engine, or null. Ollama's are environment variables (NAME = value).</summary>
    public static string? Check(string kind, string? text) => Parse(kind, text).Error;

    /// <summary>The arguments the lines make (flag, then its value when it has one), or why they cannot be used.</summary>
    public static (IReadOnlyList<string> Args, string? Error) Parse(string kind, string? text)
    {
        kind = Normal(kind);
        var args = new List<string>();
        if (string.IsNullOrWhiteSpace(text))
        {
            return (args, null);
        }
        var catalog = Of(kind);
        if (catalog is null)
        {
            return (args, $"This engine has no options to add ({kind}).");
        }
        var byName = new Dictionary<string, EngineFlag>(StringComparer.Ordinal);
        foreach (var f in catalog.Flags)
        {
            byName[f.Name] = f;
            foreach (var a in f.Aliases)
            {
                byName[a] = f;
            }
        }
        var env = kind == EngineKinds.Ollama;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#') || line.StartsWith(';'))
            {
                continue;
            }
            var m = Line().Match(line);
            if (!m.Success)
            {
                return (args, $"\"{line}\" is not an option line: write {(env ? "NAME = value" : "--flag value")}.");
            }
            var written = m.Groups[2].Value;
            var name = env ? written : (m.Groups[1].Value.Length > 0 ? m.Groups[1].Value : "--") + written;
            var value = m.Groups[3].Value.Trim();
            if (value.Length > 1 && value[0] == value[^1] && value[0] is '"' or '\'')
            {
                value = value[1..^1];
            }
            if (!byName.TryGetValue(name, out var flag))
            {
                // A single dash may be a long name written with one ("-flag"): no. Offer the nearest names.
                return (args, $"{(env ? "" : "")}{name} is not an option of {catalog.Kind} {catalog.Version}: it would stop the engine.{Nearest(byName.Keys, name)}");
            }
            if (Locked(kind, flag) is { } by)
            {
                return (args, $"{name} is set by {by}; change it there.");
            }
            if (!seen.Add(flag.Name))
            {
                return (args, $"{flag.Name} is there twice.");
            }
            if (!flag.TakesValue)
            {
                if (value.Length > 0 && !(value.Equals("true", StringComparison.OrdinalIgnoreCase) || value.Equals("on", StringComparison.OrdinalIgnoreCase)))
                {
                    return (args, $"{name} is a switch: write it alone.");
                }
                args.Add(name);
                continue;
            }
            if (value.Length == 0)
            {
                return (args, $"{name} needs a value{(flag.Choices.Length > 0 ? $" ({string.Join(", ", flag.Choices)})" : "")}.");
            }
            if (flag.Choices.Length > 0 && !flag.Choices.Contains(value, StringComparer.Ordinal))
            {
                return (args, $"{name} is one of {string.Join(", ", flag.Choices)}, not {value}.");
            }
            if (flag.Kind == "int" && !long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
            {
                return (args, $"{name} is a whole number, not {value}.");
            }
            if (flag.Kind is "float" or "number" && !double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
            {
                return (args, $"{name} is a number, not {value}.");
            }
            if (value.Contains('\0'))
            {
                return (args, $"{name}'s value has a character no argument can hold.");
            }
            args.Add(name);
            args.Add(value);
        }
        return (args, null);
    }

    private static string Nearest(IEnumerable<string> names, string wanted)
    {
        var words = wanted.Trim('-').ToLowerInvariant().Split(['-', '_'], StringSplitOptions.RemoveEmptyEntries);
        var near = names.Select(n => (Name: n, Shared: n.Trim('-').ToLowerInvariant().Split(['-', '_'], StringSplitOptions.RemoveEmptyEntries).Count(w => words.Contains(w))))
            .Where(x => x.Shared > 0 && x.Shared * 2 >= words.Length)
            .OrderByDescending(x => x.Shared).ThenBy(x => Math.Abs(x.Name.Length - wanted.Length)).Take(3).Select(x => x.Name).ToList();
        return near.Count == 0 ? "" : $" Did you mean {string.Join(", ", near)}?";
    }

    /// <summary>The extra arguments of a model's lines, already checked on save: none for a line that no longer parses (the engine would not start).</summary>
    public static IReadOnlyList<string> Extra(string kind, string? text) => Parse(kind, text) is ({ Count: > 0 } args, null) ? args : [];
}
