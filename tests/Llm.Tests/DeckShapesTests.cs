// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.IO.Compression;
using System.Xml.Linq;
using Llm.Api.Decks;

namespace Llm.Tests;

/// <summary>A slide's own shapes, its animation and its transition: kept clean, written in the outline and back, and PowerPoint's own in the file.</summary>
public sealed class DeckShapesTests
{
    private static readonly XNamespace P = "http://schemas.openxmlformats.org/presentationml/2006/main";
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";

    private static DeckSlide Slide() => new()
    {
        Layout = "bullets", Title = "Plan", Bullets = ["One", "Two", "Three"], Animation = "fly", Build = "items", Transition = "zoom",
        Shapes =
        [
            new() { Kind = "star", X = 70, Y = 8, W = 20, H = 20, Fill = "accent2", Text = "New", Rotation = 15 },
            new() { Kind = "arrow-right", X = 40, Y = 80, W = 20, H = 8, Fill = "#ff8800" },
            new() { Kind = "line", X = 10, Y = 90, W = 30, H = 0, Fill = "tx2" },
        ],
    };

    [Fact]
    public void A_slides_shapes_animation_and_transition_are_kept_clean()
    {
        var kept = DeckModel.Clean(new DeckSlide
        {
            Layout = "bullets", Title = "t", Animation = "SPIN", Build = "items", Transition = "nope",
            Shapes =
            [
                new() { Kind = "pentagram", X = -5, Y = 120, W = 500, H = 0, Fill = "javascript:x", Line = "#abc", Rotation = -90, Text = "  hi  " },
                .. Enumerable.Range(0, 20).Select(_ => new DeckShape { Kind = "ellipse" }),
            ],
        });
        // What is not known falls back or goes: no animation, the deck's transition, a rectangle, a place on the slide.
        Assert.Null(kept.Animation);
        Assert.Equal("items", kept.Build);
        Assert.Null(kept.Transition);
        Assert.Equal(DeckModel.MostShapes, kept.Shapes!.Count);
        var first = kept.Shapes[0];
        Assert.Equal(("rect", 0.0, 99.0, 100.0, 1.0, null, null, "hi", 270), (first.Kind, first.X, first.Y, first.W, first.H, first.Fill, first.Line, first.Text, first.Rotation));
        // A line has no fill and no words, its colour the fill's.
        var line = DeckModel.Clean(Slide()).Shapes![2];
        Assert.Equal(("line", null, "tx2", null), (line.Kind, line.Fill, line.Line, line.Text));
        Assert.Equal("#FF8800", DeckModel.Clean(Slide()).Shapes![1].Fill);
    }

    [Fact]
    public void The_outline_writes_them_and_reads_them_back_the_same()
    {
        var slides = DeckModel.Clean([Slide()]);
        var markdown = DeckOutline.Write("Deck", slides);
        Assert.Contains("Transition: zoom", markdown, StringComparison.Ordinal);
        Assert.Contains("Animation: fly, items", markdown, StringComparison.Ordinal);
        Assert.Contains("```shapes", markdown, StringComparison.Ordinal);
        var (_, back) = DeckOutline.Parse(markdown);
        Assert.Equal(DeckModel.Write(slides), DeckModel.Write(back));
        // A shapes block that does not read leaves the slide without them, not without the slide.
        var broken = DeckOutline.Parse("## Plan\n- a\n```shapes\n{not json\n```\n").Slides.Single();
        Assert.Null(broken.Shapes);
    }

    [Fact]
    public void The_file_has_the_shapes_the_transition_and_an_animation_PowerPoint_can_open()
    {
        var pptx = DeckPptx.Build("Deck", DeckModel.Clean([Slide()]), new Dictionary<Guid, DeckImage>(), null, DateTimeOffset.UnixEpoch, new DeckLook { Transition = "fade", Speed = "fast" });
        using var zip = new ZipArchive(new MemoryStream(pptx));
        var slide = XDocument.Load(zip.GetEntry("ppt/slides/slide1.xml")!.Open());
        // PowerPoint's own shapes, by name, one rotated a quarter-turn's fraction, one in a hex colour.
        var geometry = slide.Descendants(A + "prstGeom").Select(g => (string)g.Attribute("prst")!).ToList();
        Assert.Contains("star5", geometry);
        Assert.Contains("rightArrow", geometry);
        Assert.Contains("line", geometry);
        Assert.Contains(slide.Descendants(A + "xfrm"), x => (string?)x.Attribute("rot") == "900000");
        Assert.Contains(slide.Descendants(A + "srgbClr"), c => (string?)c.Attribute("val") == "FF8800");
        // The slide's own transition over the deck's, at the deck's speed.
        var transition = slide.Root!.Element(P + "transition")!;
        Assert.Equal("fast", (string?)transition.Attribute("spd"));
        Assert.NotNull(transition.Element(P + "zoom"));
        // One click a point (the body's paragraphs), then one for each shape, all on ids of the slide's shapes; no id twice.
        var timing = slide.Root.Element(P + "timing")!;
        var shapeIds = slide.Descendants(P + "cNvPr").Select(c => (string)c.Attribute("id")!).ToHashSet();
        var targets = timing.Descendants(P + "spTgt").Select(t => (string)t.Attribute("spid")!).ToList();
        Assert.All(targets, t => Assert.Contains(t, shapeIds));
        Assert.Equal(6, timing.Descendants(P + "cTn").Count(c => (string?)c.Attribute("nodeType") == "clickEffect"));
        var ids = timing.Descendants(P + "cTn").Select(c => (string)c.Attribute("id")!).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
        // Its transition and timing follow the colour map, as the schema orders them.
        Assert.Equal(["clrMapOvr", "transition", "timing"], slide.Root.Elements().Skip(1).Select(e => e.Name.LocalName));
        Assert.Contains(timing.Descendants(P + "bldP"), b => (string?)b.Attribute("build") == "p");
        File.WriteAllBytes(Path.Combine(AppContext.BaseDirectory, "deck-shapes.pptx"), pptx);
    }

    [Fact]
    public void Every_transition_and_every_effect_is_written_and_a_slide_with_none_has_no_timing()
    {
        foreach (var name in DeckModel.Transitions.Where(t => t != "none"))
        {
            var pptx = DeckPptx.Build("Deck", [new DeckSlide { Layout = "bullets", Title = "x", Bullets = ["a"] }], new Dictionary<Guid, DeckImage>(), null, DateTimeOffset.UnixEpoch, new DeckLook { Transition = name });
            using var zip = new ZipArchive(new MemoryStream(pptx));
            var slide = XDocument.Load(zip.GetEntry("ppt/slides/slide1.xml")!.Open());
            Assert.Single(slide.Root!.Element(P + "transition")!.Elements());
            Assert.Null(slide.Root.Element(P + "timing"));
        }
        foreach (var effect in DeckModel.Animations.Where(a => a != "none"))
        {
            var pptx = DeckPptx.Build("Deck", [new DeckSlide { Layout = "bullets", Title = "x", Bullets = ["a", "b"], Animation = effect }], new Dictionary<Guid, DeckImage>(), null, DateTimeOffset.UnixEpoch, new DeckLook());
            using var zip = new ZipArchive(new MemoryStream(pptx));
            var slide = XDocument.Load(zip.GetEntry("ppt/slides/slide1.xml")!.Open());
            Assert.Single(slide.Descendants(P + "cTn"), c => (string?)c.Attribute("nodeType") == "clickEffect");
            Assert.Null(slide.Root!.Element(P + "transition"));
        }
    }

    [Fact]
    public void A_file_read_gives_back_each_slides_transition_and_animation()
    {
        foreach (var name in DeckModel.Transitions.Where(t => t != "none"))
        {
            var pptx = DeckPptx.Build("Deck", [new DeckSlide { Layout = "bullets", Title = "x", Bullets = ["a"], Transition = name }], new Dictionary<Guid, DeckImage>(), null, DateTimeOffset.UnixEpoch, new DeckLook());
            Assert.Equal(name, DeckPptx.Read(pptx).Slides.Single().Slide.Transition);
        }
        foreach (var effect in DeckModel.Animations.Where(a => a != "none"))
        {
            var together = DeckPptx.Build("Deck", [new DeckSlide { Layout = "bullets", Title = "x", Bullets = ["a", "b"], Animation = effect }], new Dictionary<Guid, DeckImage>(), null, DateTimeOffset.UnixEpoch, new DeckLook());
            var one = DeckPptx.Read(together).Slides.Single().Slide;
            Assert.Equal((effect, "together"), (one.Animation, one.Build));
            var items = DeckPptx.Build("Deck", [new DeckSlide { Layout = "bullets", Title = "x", Bullets = ["a", "b"], Animation = effect, Build = "items" }], new Dictionary<Guid, DeckImage>(), null, DateTimeOffset.UnixEpoch, new DeckLook());
            Assert.Equal((effect, "items"), (DeckPptx.Read(items).Slides.Single().Slide.Animation, DeckPptx.Read(items).Slides.Single().Slide.Build));
        }
    }
}
