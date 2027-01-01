// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Globalization;
using System.Text;
using Llm.Api.Access;

namespace Llm.Api.Chat;

/// <summary>
/// The answers' line for Prometheus (job "app", Admin → Dashboards): requests running and waiting by model and kind (chat,
/// api), the people with one running, what the line refused (busy, too long) and the time its requests waited; and where
/// each loaded model sits (its GPUs, or RAM) with the memory the app reckons it takes there (the Hardware dashboard). Served on
/// the app's own port to the stack's network only: Traefik routes no /metrics to the app, and a request that came through it
/// (X-Forwarded-For) is refused.
/// </summary>
public static class LineMetrics
{
    public static void MapLineMetrics(this IEndpointRouteBuilder app) =>
        app.MapGet("/metrics", async (HttpContext http, AnswerGate gate, Models.EngineState engine, Gateway.ModelGateway own, Models.ModelCapacity capacity, Models.WorkingHoursBook hours) =>
        {
            // Through Traefik: X-Forwarded-For, which the forwarded-headers middleware takes in (keeping it as X-Original-For) and
            // whose client becomes the remote address. Only the stack's network (a private address, or none in tests) reads it.
            if (http.Request.Headers.ContainsKey("X-Forwarded-For") || http.Request.Headers.ContainsKey("X-Original-For")
                || http.Connection.RemoteIpAddress is { } from && !Internal(from))
            {
                return Results.NotFound();
            }
            return Results.Text(Render(gate) + RenderPlaces(engine) + RenderCapacity(engine, await capacity.GetAsync(http.RequestAborted)) + RenderHours(hours, (await own.AllRoutesAsync(http.RequestAborted)).Where(r => r.CopyOf is null).Select(r => r.Name)) + own.Metrics(), "text/plain; version=0.0.4");
        }).AllowAnonymous("Prometheus, on the stack's network: numbers of the line, no names.");

    /// <summary>Loopback, or a private network's address (10/8, 172.16/12, 192.168/16, fc00::/7, link-local).</summary>
    private static bool Internal(System.Net.IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6)
        {
            ip = ip.MapToIPv4();
        }
        if (System.Net.IPAddress.IsLoopback(ip) || ip.IsIPv6LinkLocal || ip.IsIPv6UniqueLocal)
        {
            return true;
        }
        var b = ip.GetAddressBytes();
        return b.Length == 4 && (b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254));
    }

    /// <summary>
    /// Each loaded model's memory as the app reckons it (<see cref="Models.EngineState.Places"/>): a series for each of its
    /// GPUs (on="GPU 0"), one for RAM when it keeps some there, and on a machine without GPUs all of it in RAM. A model
    /// whose figures are not known is listed once, with 0, so the dashboard still shows that it runs.
    /// </summary>
    public static string RenderPlaces(Models.EngineState engine)
    {
        var sb = new StringBuilder("# HELP arena_model_memory_bytes Memory each loaded model takes, as the app reckons it: on each of its GPUs, and in RAM.\n# TYPE arena_model_memory_bytes gauge\n");
        var gpus = engine.Hardware?.Gpus ?? 0;
        foreach (var m in engine.Now.Models.Where(m => m.Status == "loaded").OrderBy(m => m.Name, StringComparer.Ordinal))
        {
            var place = engine.Places.GetValueOrDefault(m.Name);
            var kind = place?.Kind ?? engine.KindOf(m.Name);
            void Line(string on, long bytes) =>
                sb.Append(CultureInfo.InvariantCulture, $"arena_model_memory_bytes{{model=\"{L(m.Name)}\",engine=\"{L(kind)}\",on=\"{on}\"}} {bytes}\n");
            foreach (var (gpu, bytes) in (place?.PerGpu ?? new Dictionary<int, long>()).OrderBy(g => g.Key))
            {
                Line($"GPU {gpu}", bytes);
            }
            if (place is { Ram: > 0 })
            {
                Line("RAM", place.Ram);
            }
            else if (place is null || place.PerGpu.Count == 0)
            {
                Line(gpus == 0 ? "RAM" : "not known", 0);
            }
        }
        return sb.ToString();
    }

    /// <summary>
    /// For each loaded model: its capacity as a quick test or a load test measured it (Admin → Benchmarks) (tokens a second at its best, and with how many
    /// answers at once), for a model tested; and its share of each GPU it is on (its bytes there of its bytes on GPUs), so a
    /// model's tokens are told per GPU on the dashboards: <c>sum by (gpu) (rate * on (model) group_right arena_model_gpu_share)</c>.
    /// </summary>
    public static string RenderCapacity(Models.EngineState engine, IReadOnlyDictionary<string, Models.MeasuredCapacity> measured)
    {
        var sb = new StringBuilder();
        sb.Append("# HELP arena_model_capacity_tokens_per_second The most tokens a second a loaded model made in its latest quick test's capacity or load test.\n# TYPE arena_model_capacity_tokens_per_second gauge\n");
        var loaded = engine.Now.Models.Where(m => m.Status == "loaded").Select(m => m.Name).Order(StringComparer.Ordinal).ToList();
        foreach (var m in loaded.Where(measured.ContainsKey))
        {
            sb.Append(CultureInfo.InvariantCulture, $"arena_model_capacity_tokens_per_second{{model=\"{L(m)}\"}} {measured[m].TokensPerSecond}\n");
        }
        sb.Append("# HELP arena_model_capacity_at_once How many answers at once made a loaded model's most tokens a second in its capacity test.\n# TYPE arena_model_capacity_at_once gauge\n");
        foreach (var m in loaded.Where(measured.ContainsKey))
        {
            sb.Append(CultureInfo.InvariantCulture, $"arena_model_capacity_at_once{{model=\"{L(m)}\"}} {measured[m].AtOnce}\n");
        }
        sb.Append("# HELP arena_model_gpu_share The share of a loaded model on each GPU it is on: its bytes there of its bytes on all its GPUs.\n# TYPE arena_model_gpu_share gauge\n");
        foreach (var m in loaded)
        {
            if (engine.Places.GetValueOrDefault(m) is not { PerGpu.Count: > 0 } place)
            {
                continue;
            }
            var total = place.PerGpu.Values.Sum();
            foreach (var (gpu, bytes) in place.PerGpu.OrderBy(g => g.Key))
            {
                var share = total > 0 ? (double)bytes / total : 1.0 / place.PerGpu.Count;
                sb.Append(CultureInfo.InvariantCulture, $"arena_model_gpu_share{{model=\"{L(m)}\",gpu=\"{gpu}\"}} {Math.Round(share, 4)}\n");
            }
        }
        return sb.ToString();
    }

    /// <summary>For each model with working hours: whether it is open now, and when that changes next (none: no series).</summary>
    public static string RenderHours(Models.WorkingHoursBook hours, IEnumerable<string> models)
    {
        var rows = models.Concat(hours.Schedules.SelectMany(s => s.Models)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
            .Select(m => (Name: m, Now: hours.Of(m)?.Now)).Where(m => m.Now is not null).ToList();
        var sb = new StringBuilder("# HELP arena_model_open Whether a model with working hours answers now: 1 in its hours, 0 outside them.\n# TYPE arena_model_open gauge\n");
        foreach (var (name, now) in rows)
        {
            sb.Append(CultureInfo.InvariantCulture, $"arena_model_open{{model=\"{L(name)}\"}} {(now!.IsOpen ? 1 : 0)}\n");
        }
        sb.Append("# HELP arena_model_next_change_timestamp_seconds When a model with working hours opens or closes next.\n# TYPE arena_model_next_change_timestamp_seconds gauge\n");
        foreach (var (name, now) in rows)
        {
            if ((now!.IsOpen ? now.ClosesAt : now.OpensAt) is { } at)
            {
                sb.Append(CultureInfo.InvariantCulture, $"arena_model_next_change_timestamp_seconds{{model=\"{L(name)}\"}} {at.ToUnixTimeSeconds()}\n");
            }
        }
        return sb.ToString();
    }

    private static string L(string v) => v.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal);

    public static string Render(AnswerGate gate)
    {
        var (running, waiting) = gate.Snapshot();
        var (refused, stopped, waited) = gate.Counters();
        var sb = new StringBuilder();
        void Gauge(string name, string help, IEnumerable<AnswerGate.Entry> entries)
        {
            sb.Append(CultureInfo.InvariantCulture, $"# HELP {name} {help}\n# TYPE {name} gauge\n");
            foreach (var g in entries.GroupBy(e => (e.Model, e.Kind)))
            {
                sb.Append(CultureInfo.InvariantCulture, $"{name}{{model=\"{L(g.Key.Model)}\",kind=\"{g.Key.Kind}\"}} {g.Count()}\n");
            }
        }
        Gauge("arena_line_running", "Requests running now (chat answers and API requests).", running);
        Gauge("arena_line_waiting", "Requests waiting their turn now.", waiting);
        sb.Append(CultureInfo.InvariantCulture, $"# HELP arena_line_people People with a request running now.\n# TYPE arena_line_people gauge\narena_line_people {running.Select(e => e.Person).Distinct().Count()}\n");
        sb.Append("# HELP arena_line_refused_total Requests the line refused: busy (the line was full), too_long (waited past the limit) or removed (an admin took it out).\n# TYPE arena_line_refused_total counter\n");
        foreach (var ((reason, kind), n) in refused)
        {
            sb.Append(CultureInfo.InvariantCulture, $"arena_line_refused_total{{reason=\"{reason}\",kind=\"{kind}\"}} {n}\n");
        }
        sb.Append("# HELP arena_line_stopped_total Running requests an admin stopped (Admin, Line).\n# TYPE arena_line_stopped_total counter\n");
        foreach (var (kind, n) in stopped)
        {
            sb.Append(CultureInfo.InvariantCulture, $"arena_line_stopped_total{{kind=\"{kind}\"}} {n}\n");
        }
        sb.Append("# HELP arena_line_waited_seconds Time requests waited for their turn.\n# TYPE arena_line_waited_seconds summary\n");
        foreach (var (kind, (count, seconds)) in waited)
        {
            sb.Append(CultureInfo.InvariantCulture, $"arena_line_waited_seconds_sum{{kind=\"{kind}\"}} {seconds.ToString("0.###", CultureInfo.InvariantCulture)}\narena_line_waited_seconds_count{{kind=\"{kind}\"}} {count}\n");
        }
        return sb.ToString();
    }
}
