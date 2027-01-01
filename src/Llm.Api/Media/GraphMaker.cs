// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Llm.Api.Chat;
using Llm.Core.Identity;
using Llm.Core.Media;

namespace Llm.Api.Media;

/// <summary>A graph made from a person's words: its name and its document, ready to save.</summary>
public sealed record MadeGraph(string Name, GraphDoc Doc);

/// <summary>
/// The graph maker: a person says what they want made, their chat model chooses the nodes and links, and only a graph that
/// passes the same checks as one drawn by hand is kept (what is wrong with it is said back to the model, twice at most).
/// The model names nodes and links only; ids are checked and places are set here.
/// </summary>
public static class GraphMaker
{
    public const int MostWords = 2000;
    public const int MostNodes = 30;
    private const int Attempts = 3;
    private static readonly HashSet<string> Worded = [MediaJob.Make, MediaJob.Edit, MediaJob.Speak, MediaJob.Music, MediaJob.Draw, MediaJob.Animate];

    /// <summary>The names a model gives the setting that holds a node's words, and the settings that do, in the order taken.</summary>
    private static readonly string[] SaidForWords = ["prompt", "text", "words", "value", "content"];
    private static readonly string[] HoldsWords = ["prompt", "text", "words", "instruction"];

    /// <summary>The kinds a graph can be made of here: not those holding a file of the gallery (nothing to pick yet), nor one whose module does not run.</summary>
    public static List<GraphNodeKind> Offered(Func<string, bool> has) => [.. GraphModel.Kinds.Where(k => k.Item is null && k.Type is not ("mask_paint" or "lora" or "group" or "pass" or "compare" or "note") && (k.Module is null || has(k.Module)))];

    public static string System(IReadOnlyList<GraphNodeKind> kinds)
    {
        var sb = new StringBuilder("""
            You build a graph of media steps from what the person asks for. Answer with one JSON object and nothing else:
            {"name": "a short name", "nodes": [{"id": "a", "type": "make", "params": {"prompt": "..."}}], "links": [{"from": "a", "to": "b", "in": "prompt"}]}
            Rules: use only the node types below; an id is a few letters or digits, each once; a link goes from a node's output to the named
            input of another node, of the same type; an input marked * must be linked, or (a text input) filled in the setting of the same
            name; one link into an input; no circles. Every node has an "id" and a "type"; its settings go in "params" under the names listed
            for its type. Write rich, specific prompts in the settings, in English. Use a "text" node when the same words feed several nodes.
            End what the person wants to see in a "result" node each. Use as few nodes as do the job.
            An example, for "four fox stickers, keep the second":
            {"name": "Fox sticker", "nodes": [{"id": "w", "type": "text", "params": {"text": "A die-cut sticker of a red fox, thick white border"}},
            {"id": "m", "type": "make", "params": {"count": "4"}}, {"id": "p", "type": "pick", "params": {"number": "2"}}, {"id": "r", "type": "result"}],
            "links": [{"from": "w", "to": "m", "in": "prompt"}, {"from": "m", "to": "p", "in": "in"}, {"from": "p", "to": "r", "in": "in"}]}
            Node types (inputs, output, settings):

            """);
        foreach (var k in kinds)
        {
            sb.Append("- ").Append(k.Type).Append(": ").Append(k.About);
            if (k.In.Count > 0)
            {
                sb.Append(" In: ").AppendJoin(", ", k.In.Select(p => $"{p.Name}({p.Type}){(p.Required ? "*" : "")}")).Append('.');
            }
            if (k.Out.Count > 0)
            {
                sb.Append(" Out: ").Append(k.Out[0].Type).Append('.');
            }
            if (k.Settings.Count > 0)
            {
                sb.Append(" Settings: ").AppendJoin(", ", k.Settings.Where(s => !s.More && s.Field is not ("model3d" or "refiner3d" or "strokes"))
                    .Select(s => s.Choices is { } c ? $"{s.Key} [{string.Join(" | ", c)}]" : s.Field == "number" ? $"{s.Key} ({s.Min}..{s.Max})" : s.Key)).Append('.');
            }
            sb.Append('\n');
        }
        return sb.ToString();
    }

    public static async Task<(MadeGraph? Graph, IResult? Problem)> MakeAsync(OneQuestion one, AppUser me, string words, IReadOnlyList<GraphNodeKind> kinds, CancellationToken ct)
    {
        var after = new List<JsonObject>();
        var system = System(kinds);
        var wrong = "";
        for (var attempt = 1; attempt <= Attempts; attempt++)
        {
            var asked = await one.AskAsync(me, words, system, null, 3000, "graph-make", new ModelSource(SourceKind.Media, name: "Graph"), ct, after);
            if (asked.Problem is not null)
            {
                return (null, asked.Problem);
            }
            try
            {
                return (Read(asked.Text ?? "", kinds, words), null);
            }
            catch (GraphException ex)
            {
                wrong = ex.Message;
                after.Add(new JsonObject { ["role"] = "assistant", ["content"] = asked.Text ?? "" });
                after.Add(new JsonObject { ["role"] = "user", ["content"] = $"That graph is not right: {wrong} Answer with the whole JSON again, corrected." });
            }
        }
        return (null, Endpoints.AuthEndpoints.Problem(502, "words", $"The model did not build a graph that works ({wrong}) Try again, or say it differently."));
    }

    /// <summary>
    /// A graph from the model's answer, checked; throws <see cref="GraphException"/> saying what is wrong with it. A node left
    /// without words takes the person's own <paramref name="words"/>; an input left unlinked takes the one node that can feed it.
    /// </summary>
    public static MadeGraph Read(string text, IReadOnlyList<GraphNodeKind> kinds, string words)
    {
        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        JsonObject? o = null;
        if (start >= 0 && end > start)
        {
            try
            {
                o = JsonNode.Parse(text[start..(end + 1)], null, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }) as JsonObject;
            }
            catch (JsonException)
            {
            }
        }
        if (o is null)
        {
            throw new GraphException("The answer is not a JSON object.");
        }
        static string Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s.Trim() : "";
        var nodes = new List<GraphNode>();
        foreach (var item in (o["nodes"] as JsonArray ?? []).OfType<JsonObject>())
        {
            var (id, type) = (Str(item["id"]), Str(item["type"]) is { Length: > 0 } t ? t : Str(item["kind"]));
            if (type.Length == 0)
            {
                throw new GraphException($"Node {id} has no \"type\"; every node needs one of the node types.");
            }
            var kind = kinds.FirstOrDefault(k => k.Type == type) ?? throw new GraphException($"There is no node type \"{type}\" here.");
            var settings = new Dictionary<string, string>();
            foreach (var (key, value) in item["params"] as JsonObject ?? [])
            {
                // A setting the kind does not have, or a choice it does not offer, is left at its default.
                var said = value switch { null => "", JsonValue v when v.TryGetValue<string>(out var s) => s, _ => value.ToJsonString() };
                var under = kind.Settings.All(s => s.Key != key) && SaidForWords.Contains(key)
                    ? HoldsWords.FirstOrDefault(w => kind.Settings.Any(s => s.Key == w)) ?? key : key;
                if (kind.Settings.FirstOrDefault(s => s.Key == under) is { } setting && said.Length is > 0 and <= GraphModel.MostParam
                    && setting.Choices?.Contains(said) != false)
                {
                    settings[under] = said;
                }
            }
            nodes.Add(new GraphNode(id, type, 0, 0, settings));
        }
        if (nodes.Count == 0)
        {
            throw new GraphException("There are no nodes.");
        }
        if (nodes.Count > MostNodes)
        {
            throw new GraphException($"Use at most {MostNodes} nodes.");
        }
        var links = (o["links"] as JsonArray ?? []).OfType<JsonObject>().Select(l => new GraphLink(Str(l["from"]), "out", Str(l["to"]), Str(l["in"]))).ToList();
        // A link whose input is not named, or misnamed, where only one of the target's inputs can take what comes: that one.
        links = [.. links.Select(l =>
        {
            var from = nodes.FirstOrDefault(n => n.Id == l.From);
            var to = nodes.FirstOrDefault(n => n.Id == l.To);
            if (from is null || to is null || GraphModel.Kind(to.Type)!.In.Any(p => p.Name == l.In) || GraphModel.Kind(from.Type)!.Out is not [var output, ..])
            {
                return l;
            }
            var takes = GraphModel.Kind(to.Type)!.In.Where(p => GraphModel.Joins(output.Type, p.Type)).ToList();
            return takes.Count == 1 ? l with { In = takes[0].Name } : l;
        })];
        GraphModel.Check(new GraphDoc(GraphModel.Version, nodes, links));
        // A required input left unlinked, with one node only that can feed it without closing a circle: that one.
        foreach (var node in nodes)
        {
            var kind = GraphModel.Kind(node.Type)!;
            foreach (var port in kind.In.Where(p => p.Required && !GraphModel.SettingStands(kind, p) && !links.Any(l => l.To == node.Id && l.In == p.Name)))
            {
                var after = Downstream(node.Id, links);
                var can = nodes.Where(n => !after.Contains(n.Id) && GraphModel.Kind(n.Type)!.Out is [var o, ..] && GraphModel.Joins(o.Type, port.Type)
                    && !links.Any(l => l.From == n.Id && l.To == node.Id)).ToList();
                if (can.Count == 1)
                {
                    links.Add(new GraphLink(can[0].Id, "out", node.Id, port.Name));
                }
            }
        }
        // A step that needs words to do anything, with none written or linked: the person's own.
        var own = words.Length > GraphModel.MostParam ? words[..GraphModel.MostParam] : words;
        for (var i = 0; i < nodes.Count; i++)
        {
            var node = nodes[i];
            var (setting, port) = node.Type switch
            {
                "text" => ("text", (string?)null),
                "write" => ("text", "in"),
                "style" => ("prompt", "prompt"),
                var type when Worded.Contains(type) => ("prompt", "prompt"),
                _ => ((string?)null, null),
            };
            if (setting is not null && !node.Params.ContainsKey(setting) && !links.Any(l => l.To == node.Id && l.In == port))
            {
                nodes[i] = node with { Params = new Dictionary<string, string>(node.Params) { [setting] = own } };
            }
        }
        var doc = new GraphDoc(GraphModel.Version, nodes, links);
        GraphModel.Check(doc);
        foreach (var node in nodes)
        {
            var kind = GraphModel.Kind(node.Type)!;
            foreach (var port in kind.In.Where(p => p.Required && !links.Any(l => l.To == node.Id && l.In == p.Name)))
            {
                if (!(GraphModel.SettingStands(kind, port) && node.Params.ContainsKey(port.Name)))
                {
                    throw new GraphException($"The input \"{port.Name}\" of node {node.Id} ({node.Type}) has nothing linked to it.");
                }
            }
        }
        var name = Str(o["name"]);
        return new MadeGraph(name.Length == 0 ? "A graph" : name.Length > 120 ? name[..120] : name, Arranged(doc));
    }

    /// <summary>The node and all that takes from it.</summary>
    private static HashSet<string> Downstream(string id, IReadOnlyList<GraphLink> links)
    {
        var seen = new HashSet<string> { id };
        var next = new Queue<string>([id]);
        while (next.TryDequeue(out var from))
        {
            foreach (var link in links.Where(l => l.From == from && seen.Add(l.To)))
            {
                next.Enqueue(link.To);
            }
        }
        return seen;
    }

    /// <summary>Each node in the column after all it takes from, one under another within it.</summary>
    private static GraphDoc Arranged(GraphDoc doc)
    {
        var column = new Dictionary<string, int>();
        var rows = new Dictionary<int, int>();
        var placed = GraphModel.Order(doc).Select(n =>
        {
            var at = doc.Links.Where(l => l.To == n.Id).Select(l => column[l.From] + 1).DefaultIfEmpty(0).Max();
            column[n.Id] = at;
            var row = rows.GetValueOrDefault(at);
            rows[at] = row + 1;
            return n with { X = at * 320, Y = row * 300 };
        }).ToList();
        return doc with { Nodes = placed };
    }
}
