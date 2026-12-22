// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Llm.Core.Media;

namespace Llm.Api.Media;

/// <summary>A node's connection point: what flows through it (text, picture, video, sound, mesh) and whether the node needs it linked.</summary>
public sealed record GraphPort(string Name, string Type, bool Required = true);

/// <summary>
/// A kind of node: its ports, the settings it has, the media job it makes (none: it only passes on what it holds), what it
/// needs to run (a module of this install) and about how long it takes and how much GPU memory it holds (for the editor).
/// </summary>
public sealed record GraphNodeKind(string Type, string Label, string Group, IReadOnlyList<GraphPort> In, IReadOnlyList<GraphPort> Out,
    IReadOnlyList<string> Params, string? Action, string? Module, int Seconds, int GpuMb, string? Item = null);

/// <summary>One node of a graph as saved.</summary>
public sealed record GraphNode(string Id, string Type, double X, double Y, IReadOnlyDictionary<string, string> Params);

/// <summary>A link from a node's output to another node's input.</summary>
public sealed record GraphLink(string From, string Out, string To, string In);

public sealed record GraphDoc(int Version, IReadOnlyList<GraphNode> Nodes, IReadOnlyList<GraphLink> Links);

public sealed class GraphException(string message) : Exception(message);

/// <summary>
/// The node studio's graphs: the kinds of node, a graph read and checked (kinds, links, types, no cycle), the order to run it
/// in, and a hash of what each node is made from (its settings and what flows into it), so a node whose hash is unchanged
/// keeps what it made.
/// </summary>
public static class GraphModel
{
    public const int Version = 1;
    public const int MostNodes = 80;
    public const int MostLinks = 240;
    public const int MostParam = 4000;
    public const int MostDocBytes = 512 * 1024;

    public const string Text = "text";
    public const string Picture = "picture";
    public const string Video = "video";
    public const string Sound = "sound";
    public const string Mesh = "mesh";

    public static readonly IReadOnlyList<string> Types = [Text, Picture, Video, Sound, Mesh];

    /// <summary>The media item kind each flowing type is.</summary>
    public static string? ItemKind(string type) => type switch
    {
        Picture => MediaItem.Picture, Video => MediaItem.Video, Sound => MediaItem.Sound, Mesh => MediaItem.Shape, _ => null,
    };

    private static GraphPort Words(bool required = false) => new("prompt", Text, required);

    private static GraphNodeKind Gallery(string type, string label) => new(type, label, "Inputs", [], [new("out", type)], ["item"], null, null, 0, 0, Item: type);

    public static readonly IReadOnlyList<GraphNodeKind> Kinds =
    [
        new("text", "Words", "Inputs", [], [new("out", Text)], ["text"], null, null, 0, 0),
        Gallery(Picture, "Picture from the gallery"), Gallery(Video, "Clip from the gallery"), Gallery(Sound, "Sound from the gallery"), Gallery(Mesh, "3D model from the gallery"),
        new("make", "Make a picture", "Picture", [Words()], [new("out", Picture)], ["prompt", "width", "height", "count"], MediaJob.Make, "imagegen", 25, 12000),
        new("edit", "Edit a picture", "Picture", [new("in", Picture), Words()], [new("out", Picture)], ["prompt", "strength"], MediaJob.Edit, "imagegen", 25, 12000),
        new("vary", "Make it different", "Picture", [new("in", Picture)], [new("out", Picture)], ["count"], MediaJob.Vary, "imagegen", 25, 12000),
        new("enlarge", "Enlarge", "Picture", [new("in", Picture)], [new("out", Picture)], [], MediaJob.Enlarge, "imagegen", 40, 8000),
        new("cutout", "Cut out", "Picture", [new("in", Picture)], [new("out", Picture)], [], MediaJob.Cutout, "studio", 5, 2000),
        new("move", "Set it moving", "Video", [new("in", Picture), Words()], [new("out", Video)], ["prompt", "seconds"], MediaJob.Move, "videogen", 240, 22000),
        new("speak", "Speak", "Sound", [Words()], [new("out", Sound)], ["prompt"], MediaJob.Speak, "studio", 20, 6000),
        new("music", "Make music", "Sound", [Words()], [new("out", Sound)], ["prompt", "lyrics", "seconds"], MediaJob.Music, "studio", 120, 12000),
        new("model3d", "Make a 3D model", "3D", [new("in", Picture, false), Words()], [new("out", Mesh)], ["prompt", "model"], MediaJob.Model3d, "studio", 60, 8000),
        new("result", "Result", "Outputs", [new("in", "any")], [], [], null, null, 0, 0),
    ];

    public static GraphNodeKind? Kind(string type) => Kinds.FirstOrDefault(k => k.Type == type);

    /// <summary>A gallery node's output is of the type it picks from; other nodes' are as the kind says.</summary>
    public static IReadOnlyList<GraphPort> OutOf(GraphNode node) => Kind(node.Type)?.Out ?? [];

    /// <summary>An input that words in the node's own settings can stand for when nothing is linked to it.</summary>
    public static bool SettingStands(GraphNodeKind kind, GraphPort port) => port is { Type: Text, Name: "prompt" } && kind.Params.Contains("prompt");

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string Empty => JsonSerializer.Serialize(new GraphDoc(Version, [], []), Json);

    /// <summary>A graph from its JSON, read and checked; throws <see cref="GraphException"/> saying what is wrong.</summary>
    public static GraphDoc Parse(string json)
    {
        if (Encoding.UTF8.GetByteCount(json) > MostDocBytes)
        {
            throw new GraphException("The graph is too large.");
        }
        JsonObject? o;
        try
        {
            o = JsonNode.Parse(json) as JsonObject;
        }
        catch (JsonException)
        {
            throw new GraphException("The graph is not valid JSON.");
        }
        if (o is null)
        {
            throw new GraphException("A graph is a JSON object with nodes and links.");
        }
        var version = o["version"] is JsonValue v && v.TryGetValue<int>(out var n) ? n : 0;
        if (version != Version)
        {
            throw new GraphException($"This graph is version {version}; this install reads version {Version}.");
        }
        static string Str(JsonNode? x) => x is JsonValue y && y.TryGetValue<string>(out var s) ? s : "";
        static double Num(JsonNode? x) => x is JsonValue y && y.TryGetValue<double>(out var d) && double.IsFinite(d) ? d : 0;
        var nodes = new List<GraphNode>();
        foreach (var item in o["nodes"] as JsonArray ?? [])
        {
            var node = item as JsonObject ?? throw new GraphException("A node is an object.");
            var settings = new Dictionary<string, string>();
            foreach (var (key, value) in node["params"] as JsonObject ?? [])
            {
                var text = value switch { null => "", JsonValue jv when jv.TryGetValue<string>(out var s) => s, _ => value.ToJsonString() };
                settings[key] = text.Length > MostParam ? throw new GraphException($"A setting ({key}) is longer than {MostParam:N0} characters.") : text;
            }
            nodes.Add(new GraphNode(Str(node["id"]), Str(node["type"]), Num(node["x"]), Num(node["y"]), settings));
        }
        var links = (o["links"] as JsonArray ?? []).OfType<JsonObject>().Select(l => new GraphLink(Str(l["from"]), Str(l["out"]), Str(l["to"]), Str(l["in"]))).ToList();
        var doc = new GraphDoc(version, nodes, links);
        Check(doc);
        return doc;
    }

    public static string Write(GraphDoc doc) => JsonSerializer.Serialize(new
    {
        version = doc.Version,
        nodes = doc.Nodes.Select(n => new { n.Id, n.Type, n.X, n.Y, @params = n.Params }),
        links = doc.Links.Select(l => new { l.From, l.Out, l.To, @in = l.In }),
    }, Json);

    /// <summary>Whether a link may join an output of this type to an input of that type.</summary>
    public static bool Joins(string output, string input) => input == "any" || input == output;

    /// <summary>The graph's rules: known kinds, ids once, links between real ports of the same type, one link into an input, no cycle.</summary>
    public static void Check(GraphDoc doc)
    {
        if (doc.Nodes.Count > MostNodes)
        {
            throw new GraphException($"A graph has at most {MostNodes} nodes.");
        }
        if (doc.Links.Count > MostLinks)
        {
            throw new GraphException($"A graph has at most {MostLinks} links.");
        }
        var byId = new Dictionary<string, GraphNode>();
        foreach (var node in doc.Nodes)
        {
            if (node.Id.Length is 0 or > 64 || !node.Id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
            {
                throw new GraphException("A node's id is 1 to 64 letters, digits, - or _.");
            }
            if (Kind(node.Type) is not { } kind)
            {
                throw new GraphException($"Node {node.Id}: there is no kind of node named {node.Type}.");
            }
            if (!byId.TryAdd(node.Id, node))
            {
                throw new GraphException($"Two nodes have the id {node.Id}.");
            }
            foreach (var key in node.Params.Keys.Where(k => !kind.Params.Contains(k)))
            {
                throw new GraphException($"Node {node.Id} ({kind.Label}) has no setting named {key}.");
            }
            if (kind.Item is { } item && node.Params.TryGetValue("item", out var picked) && picked.Length > 0 && !Guid.TryParse(picked, out _))
            {
                throw new GraphException($"Node {node.Id}: choose a {item} from the gallery.");
            }
        }
        var into = new HashSet<(string, string)>();
        foreach (var link in doc.Links)
        {
            if (!byId.TryGetValue(link.From, out var from) || !byId.TryGetValue(link.To, out var to))
            {
                throw new GraphException($"A link joins {link.From} to {link.To}, and one of them is not in the graph.");
            }
            if (link.From == link.To)
            {
                throw new GraphException($"Node {link.From} is linked to itself.");
            }
            var output = Kind(from.Type)!.Out.FirstOrDefault(p => p.Name == link.Out) ?? throw new GraphException($"Node {link.From} has no output named {link.Out}.");
            var input = Kind(to.Type)!.In.FirstOrDefault(p => p.Name == link.In) ?? throw new GraphException($"Node {link.To} has no input named {link.In}.");
            if (!Joins(output.Type, input.Type))
            {
                throw new GraphException($"A {output.Type} cannot go into a {input.Type} (node {link.From} to {link.To}).");
            }
            if (!into.Add((link.To, link.In)))
            {
                throw new GraphException($"Two links go into {link.In} of node {link.To}.");
            }
        }
        Order(doc);
    }

    /// <summary>The nodes in the order to run them (each after all it takes from); throws when the links go round in a circle.</summary>
    public static List<GraphNode> Order(GraphDoc doc)
    {
        var left = doc.Nodes.ToDictionary(n => n.Id, n => doc.Links.Count(l => l.To == n.Id));
        var ready = new Queue<GraphNode>(doc.Nodes.Where(n => left[n.Id] == 0));
        var order = new List<GraphNode>();
        while (ready.Count > 0)
        {
            var node = ready.Dequeue();
            order.Add(node);
            foreach (var link in doc.Links.Where(l => l.From == node.Id))
            {
                if (--left[link.To] == 0)
                {
                    ready.Enqueue(doc.Nodes.First(n => n.Id == link.To));
                }
            }
        }
        if (order.Count != doc.Nodes.Count)
        {
            var round = doc.Nodes.Where(n => left[n.Id] > 0).Select(n => n.Id);
            throw new GraphException($"The links go round in a circle (through {string.Join(", ", round.Take(5))}).");
        }
        return order;
    }

    /// <summary>The nodes a node needs, itself included: what a run up to it makes.</summary>
    public static HashSet<string> Needed(GraphDoc doc, string target)
    {
        var need = new HashSet<string> { target };
        var more = true;
        while (more)
        {
            more = false;
            foreach (var link in doc.Links.Where(l => need.Contains(l.To)))
            {
                more |= need.Add(link.From);
            }
        }
        return need;
    }

    /// <summary>
    /// What a node is made from: its kind, its settings and the hashes of what flows into it. A node with the same hash as
    /// when it was last made has the same result, so it is not made again.
    /// </summary>
    public static string Hash(GraphNode node, IEnumerable<(string Port, string Hash)> inputs)
    {
        var sb = new StringBuilder(node.Type);
        var kind = Kind(node.Type)!;
        foreach (var key in kind.Params.Order(StringComparer.Ordinal))
        {
            sb.Append('\n').Append(key).Append('=').Append(node.Params.GetValueOrDefault(key, ""));
        }
        foreach (var (port, hash) in inputs.OrderBy(i => i.Port, StringComparer.Ordinal))
        {
            sb.Append('\n').Append('<').Append(port).Append('=').Append(hash);
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())))[..24];
    }

    /// <summary>The node kinds as the editor and the API list them.</summary>
    public static object Catalog() => Kinds.Select(k => new
    {
        k.Type, k.Label, k.Group, k.Module, k.Seconds, k.GpuMb, k.Item, settings = k.Params,
        inputs = k.In.Select(p => new { p.Name, p.Type, p.Required }),
        outputs = k.Out.Select(p => new { p.Name, p.Type }),
    });
}
