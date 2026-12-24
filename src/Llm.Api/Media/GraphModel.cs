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
/// One setting of a node, as the editor shows it. <c>Field</c>: words (a text area), line, number, choice, colour, item (from
/// the gallery), strokes (painted over a picture), or one of the install's own (model3d, refiner3d, picturemodel, videomodel, upscaler,
/// lora). An empty value is the default. <c>More</c>: for who wants it, shown in the panel only.
/// </summary>
public sealed record GraphSetting(string Key, string Label, string Field, IReadOnlyList<string>? Choices = null, string? Default = null,
    double? Min = null, double? Max = null, double? Step = null, string? Hint = null, bool More = false);

/// <summary>
/// A kind of node: its ports, its settings, the media job it makes (none: it only passes on what it holds, works on words, or
/// works on pictures on the studio server: <c>Op</c>), what it needs to run (a module of this install), about how long it
/// takes and how much GPU memory it holds, and a line saying what it does (for the editor and its search).
/// </summary>
public sealed record GraphNodeKind(string Type, string Label, string Group, IReadOnlyList<GraphPort> In, IReadOnlyList<GraphPort> Out,
    IReadOnlyList<GraphSetting> Settings, string? Action, string? Module, int Seconds, int GpuMb, string? Item = null, string? Op = null, string About = "")
{
    public IEnumerable<string> Params => Settings.Select(s => s.Key);
}

/// <summary>One node of a graph as saved.</summary>
public sealed record GraphNode(string Id, string Type, double X, double Y, IReadOnlyDictionary<string, string> Params);

/// <summary>A link from a node's output to another node's input.</summary>
public sealed record GraphLink(string From, string Out, string To, string In);

public sealed record GraphDoc(int Version, IReadOnlyList<GraphNode> Nodes, IReadOnlyList<GraphLink> Links);

public sealed class GraphException(string message) : Exception(message);

/// <summary>
/// The builder graphs of Media: the kinds of node, a graph read and checked (kinds, links, types, no cycle), the order to run it
/// in, and a hash of what each node is made from (its settings and what flows into it), so a node whose hash is unchanged
/// keeps what it made.
/// </summary>
public static class GraphModel
{
    public const int Version = 1;
    public const int MostNodes = 150;
    public const int MostLinks = 400;
    public const int MostParam = 4000;
    /// <summary>A mask painted by hand, at most this many characters.</summary>
    public const int MostStrokes = 40_000;
    public const int MostDocBytes = 512 * 1024;

    public const string Text = "text";
    public const string Picture = "picture";
    public const string Video = "video";
    public const string Sound = "sound";
    public const string Mesh = "mesh";
    public const string Vector = "vector";
    /// <summary>LoRAs and how strongly each is applied: one a line, "0.8 name.safetensors".</summary>
    public const string Lora = "lora";
    /// <summary>Whatever comes: an input that takes all, and the output of a node that passes on what it takes.</summary>
    public const string Any = "any";

    public static readonly IReadOnlyList<string> Types = [Text, Picture, Video, Sound, Mesh, Vector, Lora];

    /// <summary>The media item kind each flowing type is.</summary>
    public static string? ItemKind(string type) => type switch
    {
        Picture => MediaItem.Picture, Video => MediaItem.Video, Sound => MediaItem.Sound, Mesh => MediaItem.Shape, Vector => MediaItem.Vector, _ => null,
    };

    /// <summary>Settings any node may have, which change nothing it makes: its own name, colour, and folded away; and switched off (passed by).</summary>
    public static readonly IReadOnlyList<string> Looks = ["_title", "_color", "_closed", "_w", "_h"];

    public const string Off = "_off";

    private static GraphPort Words(bool required = false) => new("prompt", Text, required);
    private static GraphPort In(string type, string name = "in", bool required = true) => new(name, type, required);
    private static IReadOnlyList<GraphPort> Out(string type) => [new("out", type)];

    private static GraphSetting Area(string key, string label, string? hint = null) => new(key, label, "words", Hint: hint);
    private static GraphSetting Line(string key, string label, string? hint = null) => new(key, label, "line", Hint: hint);
    private static GraphSetting Num(string key, string label, double min, double max, double step = 1, string? def = null, string? hint = null) =>
        new(key, label, "number", Default: def, Min: min, Max: max, Step: step, Hint: hint);
    private static GraphSetting Choice(string key, string label, params string[] choices) => new(key, label, "choice", choices, choices[0]);
    private static GraphSetting Colour(string key, string label, string def = "#ffffff") => new(key, label, "colour", Default: def);

    private static readonly GraphSetting Seed = Num("seed", "Seed", 0, 4294967295, hint: "Empty: a new one each time it is made. The same seed and words make the same again.");
    private static readonly GraphSetting Prompt = Area("prompt", "Words", "Used when nothing is linked to the words input.");

    private static GraphPort Loras => new("lora", Lora, false);

    private static GraphSetting Extra(GraphSetting s) => s with { More = true };
    private static GraphSetting Own(string key, string label, string field, string? hint = "Empty: the default.") => new(key, label, field, Hint: hint, More: true);

    /// <summary>How a picture or video model draws, for who knows it: each empty is the model's own.</summary>
    private static IReadOnlyList<GraphSetting> Drawing(string model) =>
    [
        Own("model", "Model", model), Extra(Area("negative", "Leave out", "What should not be in it. A model guided only by the words ignores this.")),
        Extra(Num("steps", "Steps", 1, 100, hint: "Empty: the model's own. More takes longer.")), Extra(Num("cfg", "Guidance (CFG)", 0, 30, 0.1, hint: "How closely it keeps to the words. Empty: the model's own.")),
        new("sampler", "Sampler", "choice", ["", .. SdServer.Samplers], "", More: true), new("scheduler", "Scheduler", "choice", ["", .. SdServer.Schedulers], "", More: true),
    ];

    private static GraphNodeKind Gallery(string type, string label) => new(type, label, "Inputs", [], Out(type), [new("item", "From the gallery", "item")],
        null, null, 0, 0, Item: type, About: "A file of yours, to work from.");

    private static GraphNodeKind Word(string type, string label, IReadOnlyList<GraphPort> ins, IReadOnlyList<GraphSetting> settings, string about) =>
        new(type, label, "Words", ins, Out(Text), settings, null, null, 0, 0, About: about);

    /// <summary>A picture worked on by the studio server without a model.</summary>
    private static GraphNodeKind Tool(string op, string label, IReadOnlyList<GraphSetting> settings, string about, IReadOnlyList<GraphPort>? ins = null) =>
        new(op, label, "Picture tools", ins ?? [In(Picture)], Out(Picture), settings, null, "studio", 2, 0, Op: op, About: about);

    private static GraphNodeKind Mask(string op, string label, IReadOnlyList<GraphSetting> settings, string about, IReadOnlyList<GraphPort>? ins = null) =>
        Tool(op, label, settings, about, ins) with { Group = "Masks" };

    private static readonly IReadOnlyList<GraphPort> Pair = [In(Picture, "a"), In(Picture, "b")];

    public static readonly IReadOnlyList<GraphNodeKind> Kinds =
    [
        new("text", "Words", "Inputs", [], Out(Text), [Area("text", "Words")], null, null, 0, 0, About: "Words to feed other nodes."),
        Gallery(Picture, "Picture from the gallery"), Gallery(Video, "Clip from the gallery"), Gallery(Sound, "Sound from the gallery"),
        Gallery(Mesh, "3D model from the gallery"), Gallery(Vector, "Drawing from the gallery"),

        Word("join", "Join words", [In(Text, "a", false), In(Text, "b", false), In(Text, "c", false)], [Line("between", "Between them", "Empty: a comma and a space.")],
            "Up to three pieces of words as one."),
        Word("template", "Fill a template", [In(Text, "a", false), In(Text, "b", false)], [Area("template", "Template", "{a} and {b} are what is linked.")],
            "Your sentence with the linked words put in."),
        Word("replace", "Find and replace", [In(Text)], [Line("find", "Find"), Line("with", "Replace with")], "Changes words in what flows through."),
        Word("choose", "Pick one line", [In(Text, "in", false)], [Area("lines", "Choices", "One on each line."), Num("number", "Which one", 1, 200, hint: "Empty: one by chance.")],
            "One of several choices, by number or by chance."),
        Word("style", "Add a style", [Words()],
            [Prompt,
             Choice("medium", "Medium", "any", "photograph", "oil painting", "watercolour", "pencil drawing", "3D render", "flat vector art", "anime", "pixel art", "paper cut-out"),
             Choice("light", "Light", "any", "golden hour", "soft studio light", "dramatic shadows", "overcast", "neon at night", "candlelight", "backlit"),
             Choice("shot", "View", "any", "close-up", "wide shot", "from above", "from below", "isometric", "portrait, 85 mm lens", "macro")],
            "Puts a medium, a light and a view after your words."),
        Word("write", "Ask the chat model", [In(Text, "in", false)],
            [Choice("task", "Task", "improve a picture prompt", "translate to English", "describe a scene for a clip", "write song lyrics", "write narration", "my own instruction"),
             Area("instruction", "Instruction", "For your own instruction; or added to the task."), Area("text", "Words", "Used when nothing is linked.")],
            "Your chat model writes: better prompts, translations, lyrics, narration."),
        new("describe", "Describe a picture", "Words", [In(Picture)], Out(Text), [Choice("task", "As", "a prompt that would make it", "a caption", "the words written in it", "my own question"), Area("instruction", "Question", "For your own question; or added to it.")],
            null, null, 10, 0, About: "Your chat model looks at a picture and writes: a prompt, a caption, its words. It needs a model that sees pictures."),

        new("make", "Make a picture", "Picture", [Words(), Loras], Out(Picture),
            [Prompt, Num("width", "Width", 64, 2048, 16, hint: "Empty: 1024."), Num("height", "Height", 64, 2048, 16), Num("count", "How many", 1, 4, hint: "Use Take one to choose among them."), Seed,
             .. Drawing("picturemodel"), Extra(Num("refine", "Draw again larger", 1, 2, 0.25, hint: "A second pass: the picture made this many times as large and drawn over, for finer detail. Empty or 1: none.")),
             Extra(Num("refineStrength", "How much is drawn again", 0.05, 0.95, 0.05, "0.4")), Own("upscaler", "Enlarged for it by", "upscaler", "Empty: plainly.")],
            MediaJob.Make, "imagegen", 25, 12000, About: "A picture from words."),
        new("edit", "Edit a picture", "Picture", [In(Picture), Words(), In(Picture, "also", false), In(Picture, "third", false), Loras], Out(Picture),
            [Prompt, Num("strength", "How much to change", 0.2, 0.9, 0.05), Seed, .. Drawing("picturemodel")],
            MediaJob.Edit, "imagegen", 25, 12000, About: "Changes a picture as your words say, or puts up to three pictures together."),
        new("vary", "Make it different", "Picture", [In(Picture), Words(), Loras], Out(Picture),
            [Num("count", "How many", 1, 4), Num("strength", "How different", 0.2, 0.9, 0.05), Seed, Extra(Prompt with { Hint = "Empty: the words the picture was made from." }), .. Drawing("picturemodel")],
            MediaJob.Vary, "imagegen", 25, 12000, About: "Variations of a picture."),
        new("inpaint", "Change a part", "Picture", [In(Picture), In(Picture, "mask"), Words(), Loras], Out(Picture), [Prompt, Seed, .. Drawing("picturemodel")],
            MediaJob.Edit, "imagegen", 25, 12000, About: "Draws again only where a mask is white, as your words say (inpainting)."),
        new("extend", "Extend a picture", "Picture", [In(Picture), Words(), Loras], Out(Picture),
            [Prompt with { Hint = "All that is in the larger picture, the part you have too. Empty: the words the picture was made with." }, Num("left", "Left", 0, 1, 0.05, "0"), Num("right", "Right", 0, 1, 0.05, "0"), Num("top", "Above", 0, 1, 0.05, "0"), Num("bottom", "Below", 0, 1, 0.05, "0"), Seed, .. Drawing("picturemodel")],
            MediaJob.Edit, "imagegen", 25, 12000, About: "Draws what is beyond the picture's edges (outpainting). A side's share of the picture: 0.5 is half as much again."),
        new("lora", "Add a LoRA", "Picture", [In(Lora, required: false)], Out(Lora), [new("lora", "LoRA", "lora"), Num("weight", "How strongly", -2, 2, 0.05, "1")], null, null, 0, 0,
            About: "A style or a character added to the model that makes a picture or clip. Link several one after another."),
        new("enlarge", "Enlarge", "Picture", [In(Picture)], Out(Picture), [Own("upscaler", "Upscaler", "upscaler")], MediaJob.Enlarge, "imagegen", 40, 8000, About: "Four times as large."),
        new("cutout", "Cut out", "Picture", [In(Picture)], Out(Picture), [], MediaJob.Cutout, "studio", 5, 2000, About: "Takes the background away."),

        Tool("resize", "Resize", [Num("width", "Width", 1, 8192), Num("height", "Height", 1, 8192), Choice("fit", "With both", "stretch", "cover", "contain"),
            Num("scale", "Or scale by", 0.05, 8, 0.05, "0.5")], "A new size, by pixels or by scale."),
        Tool("crop", "Crop", [Choice("shape", "Shape", "1:1", "16:9", "9:16", "4:3", "3:4", "3:2", "2:3", "21:9"), Num("keep", "How much", 0.1, 1, 0.05, "1"),
            Num("across", "Across", 0, 1, 0.05, "0.5"), Num("down", "Down", 0, 1, 0.05, "0.5")], "Cuts to a shape."),
        Tool("rotate", "Rotate", [Num("angle", "Degrees", -360, 360, 1, "90")], "Turns a picture."),
        Tool("flip", "Mirror", [Choice("way", "Way", "left to right", "upside down")], "Mirrors a picture."),
        Tool("adjust", "Adjust colour", [Num("brightness", "Brightness", 0, 3, 0.05, "1"), Num("contrast", "Contrast", 0, 3, 0.05, "1"),
            Num("saturation", "Saturation", 0, 3, 0.05, "1"), Num("sharpness", "Sharpness", 0, 3, 0.05, "1"), Num("warmth", "Warmth", -1, 1, 0.05, "0")],
            "Brightness, contrast, colour and warmth."),
        Tool("filter", "Filter", [Choice("filter", "Filter", "grayscale", "sepia", "invert", "blur", "sharpen", "edges", "emboss", "posterize", "pixelate", "vignette", "autocontrast"),
            Num("amount", "Amount", 0, 1, 0.05, "0.5")], "A look: black and white, sepia, blur, edges and more."),
        Tool("blend", "Blend two", [Choice("mode", "Way", "normal", "multiply", "screen", "overlay", "soft light", "difference", "lighten", "darken", "add"),
            Num("opacity", "Strength", 0, 1, 0.05, "0.5")], "Mixes two pictures.", Pair),
        Tool("overlay", "Place on top", [Num("size", "Size", 0.02, 2, 0.01, "0.4"), Num("across", "Across", 0, 1, 0.01, "0.5"), Num("down", "Down", 0, 1, 0.01, "0.5"),
            Num("opacity", "Opacity", 0, 1, 0.05, "1")], "Puts the second picture (a cut-out, a logo) on the first.", Pair),
        Tool("grid", "Side by side", [Num("across", "Across", 1, 4, 1, "2"), Num("gap", "Gap", 0, 200, 1, "8"), Colour("colour", "Between them")],
            "Two to four pictures in one.", [In(Picture, "a"), In(Picture, "b"), In(Picture, "c", false), In(Picture, "d", false)]),
        Tool("backdrop", "Put a background", [Colour("colour", "Colour")], "A colour behind a cut-out."),
        Tool("frame", "Add a frame", [Num("width", "Width", 0.005, 0.5, 0.005, "0.05"), Colour("colour", "Colour")], "A border around a picture."),
        Tool("caption", "Write on it", [Area("words", "Words on the picture"), Choice("place", "Where", "bottom", "middle", "top"),
            Num("size", "Size", 0.02, 0.3, 0.01, "0.06"), Colour("colour", "Colour")], "Words on a picture: a poster, a card, a title.",
            [In(Picture), In(Text, "words", false)]),

        Tool("match", "Match colours", [Num("amount", "Amount", 0, 1, 0.05, "1")], "The first picture in the second's colours.", Pair),
        Tool("merge", "Put together by a mask", [], "The second picture over the first, only where the mask is white.", [In(Picture, "under"), In(Picture, "over"), In(Picture, "mask")]),

        Mask("mask_paint", "Paint a mask", [new("strokes", "Painted", "strokes", Hint: "Run up to the picture first, then paint over it here."), Num("soft", "Soft edge", 0, 1, 0.05, "0.05")],
            "White where you painted: the part to change."),
        new("mask_words", "Find by words", "Masks", [In(Picture), In(Text, "words", false)], Out(Picture), [Line("words", "What to find", "One thing, in English: the sky, a hat."), Num("sure", "How sure", 0, 1, 0.05, "0.5")],
            null, "studio", 5, 0, About: "White where the thing you name is in the picture."),
        Mask("mask_shape", "Shape", [Choice("shape", "Shape", "ellipse", "rectangle", "fade down", "fade up", "fade left", "fade right"), Num("across", "Across", 0, 1, 0.01, "0.5"), Num("down", "Down", 0, 1, 0.01, "0.5"),
            Num("width", "Width", 0.01, 2, 0.01, "0.5"), Num("height", "Height", 0.01, 2, 0.01, "0.5"), Num("soft", "Soft edge", 0, 1, 0.05, "0.05")], "An ellipse, a rectangle or a fade, the size of the picture."),
        Mask("mask_clear", "From a cut-out", [Choice("which", "White is", "the object", "the background")], "White where a cut-out holds its object, or all around it."),
        Mask("mask_bright", "By brightness", [Num("least", "From", 0, 1, 0.05, "0.5"), Num("most", "To", 0, 1, 0.05, "1"), Num("soft", "Soft edge", 0, 1, 0.05, "0")], "White where the picture is this bright."),
        Mask("mask_change", "Change a mask", [Num("grow", "Grow (or shrink)", -0.2, 0.2, 0.01, "0"), Num("soft", "Soften", 0, 1, 0.05, "0"), Choice("turn", "Turn", "as it is", "inside out")], "Grown, shrunk, softened or turned inside out."),
        Mask("mask_join", "Two masks", [Choice("way", "White is", "both", "where they meet", "the first without the second")], "Two masks as one.", Pair),
        Mask("mask_cut", "Cut out by a mask", [], "The picture where the mask is white, see-through elsewhere.", [In(Picture), In(Picture, "mask")]),

        new("draw", "Draw a vector", "Vector", [Words()], Out(Vector), [Prompt], MediaJob.Draw, null, 60, 0, About: "An SVG drawing from words, by your chat model."),
        new("trace", "Trace into vector", "Vector", [In(Picture)], Out(Vector), [Choice("trace", "Traced as", "illustration", "logo", "lineart", "photo")],
            MediaJob.Trace, null, 30, 0, About: "A picture turned into clean shapes."),
        new("animate", "Animate a drawing", "Vector", [In(Vector), Words()], Out(Vector), [Prompt], MediaJob.Animate, null, 60, 0, About: "The drawing's parts set moving as you say."),

        new("move", "Set it moving", "Video", [In(Picture), Words(), Loras], Out(Video), [Prompt, Num("seconds", "Seconds", 1, 10), Seed, .. Drawing("videomodel")],
            MediaJob.Move, "videogen", 240, 22000, About: "A short clip from a picture."),
        new("speak", "Speak", "Sound", [Words()], Out(Sound), [Prompt], MediaJob.Speak, "studio", 20, 6000, About: "Words spoken aloud."),
        new("music", "Make music", "Sound", [Words(), In(Text, "lyrics", false)], Out(Sound),
            [Area("prompt", "Style", "The genre, the instruments, the mood."), Area("lyrics", "Lyrics"), Num("seconds", "Seconds", 5, 240), Extra(Choice("detail", "Work", "normal", "draft", "fine")), Extra(Seed)],
            MediaJob.Music, "studio", 120, 12000, About: "A piece of music, with lyrics if you like."),
        new("model3d", "Make a 3D model", "3D", [In(Picture, required: false), Words()], Out(Mesh), [Prompt, new("model", "3D model", "model3d", Hint: "Empty: the default."), Extra(Num("faces", "Faces at most", 1000, 1000000, 1000, "200000")), Extra(Seed)],
            MediaJob.Model3d, "studio", 60, 8000, About: "A 3D model from a picture or words."),
        new("refine3d", "Refine a 3D model", "3D", [In(Mesh), In(Picture, "also", false)], Out(Mesh), [new("model", "Refiner", "refiner3d", Hint: "Empty: the first."), Extra(Num("faces", "Faces at most", 1000, 1000000, 1000, "500000")), Extra(Seed)],
            MediaJob.Refine3d, "studio", 120, 6000, About: "A 3D model's shape made finer from the picture it was made of, or another of it from its front."),

        new("pick", "Take one", "Flow", [In(Picture)], Out(Picture), [Num("number", "Which one", 1, 4, def: "1")], null, null, 0, 0,
            About: "One of the pictures a node made."),
        new("pass", "Join point", "Flow", [In(Any)], Out(Any), [], null, null, 0, 0, About: "Passes on what comes, to lead a line around other nodes."),
        new("compare", "Compare two", "Flow", [In(Picture, "a"), In(Picture, "b")], [], [], null, null, 0, 0, About: "Two pictures one over the other, with a line to slide between them."),
        new("group", "Group", "Flow", [], [], [], null, null, 0, 0, About: "A frame around nodes that belong together: they move with it."),
        new("note", "Note", "Flow", [], [], [Area("text", "Note")], null, null, 0, 0, About: "Words for people reading the graph; it does nothing."),
        new("result", "Result", "Flow", [In("any")], [], [], null, null, 0, 0, About: "What the graph is for, shown large."),
    ];

    public static GraphNodeKind? Kind(string type) => Kinds.FirstOrDefault(k => k.Type == type);

    /// <summary>A gallery node's output is of the type it picks from; other nodes' are as the kind says.</summary>
    public static IReadOnlyList<GraphPort> OutOf(GraphNode node) => Kind(node.Type)?.Out ?? [];

    /// <summary>An input that words in the node's own settings can stand for when nothing is linked to it.</summary>
    public static bool SettingStands(GraphNodeKind kind, GraphPort port) => port.Type == Text && kind.Params.Contains(port.Name);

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
                settings[key] = text.Length > (key == "strokes" ? MostStrokes : MostParam)
                    ? throw new GraphException(key == "strokes" ? "The painting is too detailed: use a wider brush." : $"A setting ({key}) is longer than {MostParam:N0} characters.") : text;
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
    public static bool Joins(string output, string input) => input == Any || output == Any || input == output;

    /// <summary>The type that leaves a node: its kind's, or, of a node that passes on, that of what comes into it ("any" when nothing does).</summary>
    public static string TypeOf(IReadOnlyDictionary<string, GraphNode> nodes, IReadOnlyList<GraphLink> links, GraphNode node)
    {
        var seen = new HashSet<string>();
        while (seen.Add(node.Id))
        {
            var type = Kind(node.Type)?.Out is [var output, ..] ? output.Type : Any;
            if (type != Any || links.FirstOrDefault(l => l.To == node.Id) is not { } into || !nodes.TryGetValue(into.From, out var from))
            {
                return type;
            }
            node = from;
        }
        return Any;
    }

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
            foreach (var key in node.Params.Keys.Where(k => !kind.Params.Contains(k) && !Looks.Contains(k) && k != Off))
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
            var flows = output.Type == Any ? TypeOf(byId, doc.Links, from) : output.Type;
            if (!Joins(flows, input.Type))
            {
                throw new GraphException($"A {flows} cannot go into a {input.Type} (node {link.From} to {link.To}).");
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
            // Settings added later say nothing while they are empty: what a graph made before them is still what it would make.
            if (node.Params.GetValueOrDefault(key, "").Length == 0 && kind.Settings.First(s => s.Key == key).More)
            {
                continue;
            }
            sb.Append('\n').Append(key).Append('=').Append(node.Params.GetValueOrDefault(key, ""));
        }
        sb.Append(node.Params.GetValueOrDefault(Off, "") == "1" ? "\noff" : "");
        foreach (var (port, hash) in inputs.OrderBy(i => i.Port, StringComparer.Ordinal))
        {
            sb.Append('\n').Append('<').Append(port).Append('=').Append(hash);
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())))[..24];
    }

    /// <summary>The node kinds as the editor and the API list them.</summary>
    public static object Catalog() => Kinds.Select(k => new
    {
        k.Type, k.Label, k.Group, k.Module, k.Seconds, k.GpuMb, k.Item, k.About, k.Settings,
        inputs = k.In.Select(p => new { p.Name, p.Type, p.Required }),
        outputs = k.Out.Select(p => new { p.Name, p.Type }),
    });
}
