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

    /// <summary>The kinds a graph can be made of here: not those holding a file of the gallery (nothing to pick yet), nor one whose module does not run.</summary>
    public static List<GraphNodeKind> Offered(Func<string, bool> has) => [.. GraphModel.Kinds.Where(k => k.Item is null && (k.Module is null || has(k.Module)))];

    public static string System(IReadOnlyList<GraphNodeKind> kinds)
    {
        var sb = new StringBuilder("""
            You build a graph of media steps from what the person asks for. Answer with one JSON object and nothing else:
            {"name": "a short name", "nodes": [{"id": "a", "type": "make", "params": {"prompt": "..."}}], "links": [{"from": "a", "to": "b", "in": "prompt"}]}
            Rules: use only the node types below; an id is a few letters or digits, each once; a link goes from a node's output to the named
            input of another node, of the same type; an input marked * must be linked, or (a text input) filled in the setting of the same
            name; one link into an input; no circles. Write rich, specific prompts in the settings, in English. Use a "text" node when the
            same words feed several nodes. End what the person wants to see in a "result" node each. Use as few nodes as do the job.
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
                sb.Append(" Settings: ").AppendJoin(", ", k.Settings.Where(s => s.Field != "model3d")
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
            var asked = await one.AskAsync(me, words, system, null, 3000, "graph-make", ct, after);
            if (asked.Problem is not null)
            {
                return (null, asked.Problem);
            }
            try
            {
                return (Read(asked.Text ?? "", kinds), null);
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

    /// <summary>A graph from the model's answer, checked; throws <see cref="GraphException"/> saying what is wrong with it.</summary>
    public static MadeGraph Read(string text, IReadOnlyList<GraphNodeKind> kinds)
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
            var (id, type) = (Str(item["id"]), Str(item["type"]));
            var kind = kinds.FirstOrDefault(k => k.Type == type) ?? throw new GraphException($"There is no node type \"{type}\" here.");
            var settings = new Dictionary<string, string>();
            foreach (var (key, value) in item["params"] as JsonObject ?? [])
            {
                // A setting the kind does not have, or a choice it does not offer, is left at its default.
                var said = value switch { null => "", JsonValue v when v.TryGetValue<string>(out var s) => s, _ => value.ToJsonString() };
                if (kind.Settings.FirstOrDefault(s => s.Key == key) is { } setting && said.Length is > 0 and <= GraphModel.MostParam
                    && setting.Choices?.Contains(said) != false)
                {
                    settings[key] = said;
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
        // A step that needs words to do anything, with none written or linked, would only fail when run.
        foreach (var node in nodes.Where(n => Worded.Contains(n.Type) && !n.Params.ContainsKey("prompt") && !links.Any(l => l.To == n.Id && l.In == "prompt")))
        {
            throw new GraphException($"Node {node.Id} ({node.Type}) has no words: write its \"prompt\" setting, or link words to it.");
        }
        var name = Str(o["name"]);
        return new MadeGraph(name.Length == 0 ? "A graph" : name.Length > 120 ? name[..120] : name, Arranged(doc));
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
