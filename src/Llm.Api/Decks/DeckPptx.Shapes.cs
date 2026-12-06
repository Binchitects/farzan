// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Llm.Api.Decks;

public static partial class DeckPptx
{
    private sealed partial class SlideWriter
    {
        /// <summary>One thing a click brings in: a shape by its id, and one paragraph of it (or all of it when null).</summary>
        private readonly record struct Target(int Id, int? Paragraph);

        /// <summary>
        /// The slide's own shapes, over what its layout shows: PowerPoint's own shapes by their names, in their colours (a theme
        /// colour of the template, or a hex), rotated, with their words; each editable there. Returns their ids.
        /// </summary>
        private List<int> FreeShapes(IEnumerable<DeckShape> shapes)
        {
            var ids = new List<int>();
            foreach (var s in shapes)
            {
                var id = ++_shape;
                ids.Add(id);
                var geometry = DeckModel.ShapeKinds[s.Kind];
                var (x, y, w, h) = (X(s.X / 100), Y(s.Y / 100), X(s.W / 100), Y(s.H / 100));
                string Paint(string c) => c.StartsWith('#') ? $"<a:srgbClr val=\"{c[1..]}\"/>" : $"<a:schemeClr val=\"{c}\"/>";
                var fill = s.Fill is { } f ? $"<a:solidFill>{Paint(f)}</a:solidFill>" : "<a:noFill/>";
                var line = s.Line is { } l ? $"<a:ln w=\"{(s.Kind == "line" ? 38100 : 19050)}\"><a:solidFill>{Paint(l)}</a:solidFill></a:ln>" : "<a:ln><a:noFill/></a:ln>";
                var rot = s.Rotation == 0 ? "" : $" rot=\"{s.Rotation * 60000}\"";
                var color = s.Fill is { } fc ? (fc.StartsWith('#') ? HexContrast(fc[1..]) : On(fc)) : "tx1";
                var text = s.Text is { Length: > 0 } t
                    ? $"<p:txBody><a:bodyPr wrap=\"square\" lIns=\"91440\" rIns=\"91440\" anchor=\"ctr\">{Autofit([t], w - 182880, h - 91440, 18)}</a:bodyPr><a:lstStyle/>{Linked(t, RunProps(18, color: color), "ctr")}</p:txBody>"
                    : "<p:txBody><a:bodyPr/><a:lstStyle/><a:p><a:endParaRPr lang=\"en-US\"/></a:p></p:txBody>";
                _shapes.Append(CultureInfo.InvariantCulture, $"<p:sp><p:nvSpPr><p:cNvPr id=\"{id}\" name=\"Shape {id}\"/><p:cNvSpPr/><p:nvPr/></p:nvSpPr>")
                    .Append(CultureInfo.InvariantCulture, $"<p:spPr><a:xfrm{rot}><a:off x=\"{x}\" y=\"{y}\"/><a:ext cx=\"{w}\" cy=\"{h}\"/></a:xfrm><a:prstGeom prst=\"{geometry}\"><a:avLst/></a:prstGeom>{fill}{line}</p:spPr>")
                    .Append(text).Append("</p:sp>");
            }
            return ids;
        }

        /// <summary>"tx1" or "bg1": the theme's dark words or its paper, whichever reads on a hex colour.</summary>
        private static string HexContrast(string hex)
        {
            double Channel(int at)
            {
                var c = int.Parse(hex.AsSpan(at, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255.0;
                return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
            }
            return 0.2126 * Channel(0) + 0.7152 * Channel(2) + 0.0722 * Channel(4) > 0.4 ? "tx1" : "bg1";
        }

        [GeneratedRegex("<p:(sp|graphicFrame|pic)>(.*?)</p:\\1>", RegexOptions.Singleline)]
        private static partial Regex ShapeBlock();

        [GeneratedRegex("<p:cNvPr id=\"(\\d+)\" name=\"([A-Za-z]+) \\d+\"")]
        private static partial Regex ShapeName();

        /// <summary>
        /// What a click brings in, from the shapes written so far: every shape of the layout but its title (a body's paragraphs
        /// one at a time when it builds by item), and then the slide's own shapes.
        /// </summary>
        private static List<(Target Target, string Kind)> Animatable(string layoutXml, IReadOnlyList<int> own, bool byItem)
        {
            var found = new List<(Target, string)>();
            foreach (Match block in ShapeBlock().Matches(layoutXml))
            {
                var name = ShapeName().Match(block.Value);
                if (!name.Success || block.Value.Contains("type=\"title\"", StringComparison.Ordinal) || block.Value.Contains("type=\"ctrTitle\"", StringComparison.Ordinal))
                {
                    continue;
                }
                var id = int.Parse(name.Groups[1].Value, CultureInfo.InvariantCulture);
                var kind = block.Groups[1].Value switch { "pic" => "pic", "graphicFrame" => name.Groups[2].Value == "Chart" ? "chart" : "table", _ => "sp" };
                var paragraphs = kind == "sp" && name.Groups[2].Value == "Placeholder" ? Regex.Count(block.Value, "<a:p>|<a:p ") : 0;
                if (byItem && paragraphs > 1)
                {
                    for (var p = 0; p < paragraphs; p++)
                    {
                        found.Add((new Target(id, p), kind));
                    }
                }
                else
                {
                    found.Add((new Target(id, null), kind));
                }
            }
            found.AddRange(own.Select(i => (new Target(i, null), "sp")));
            return found;
        }

        /// <summary>
        /// The slide's animation: each thing brought in with the effect, all on one click (together) or one a click (items). Null
        /// when there is nothing to bring in. The effects are PowerPoint's own entrance ones.
        /// </summary>
        private static string? Timing(string effect, bool byItem, IReadOnlyList<(Target Target, string Kind)> things)
        {
            if (effect is "none" || things.Count == 0)
            {
                return null;
            }
            int[] id = [2];
            var steps = byItem ? things.Select(t => (IReadOnlyList<(Target Target, string Kind)>)[t]).ToList() : [things];
            var main = new StringBuilder();
            foreach (var step in steps)
            {
                var (outer, inner) = (++id[0], ++id[0]);
                main.Append(CultureInfo.InvariantCulture, $"<p:par><p:cTn id=\"{outer}\" fill=\"hold\"><p:stCondLst><p:cond delay=\"indefinite\"/></p:stCondLst><p:childTnLst><p:par><p:cTn id=\"{inner}\" fill=\"hold\"><p:stCondLst><p:cond delay=\"0\"/></p:stCondLst><p:childTnLst>");
                for (var i = 0; i < step.Count; i++)
                {
                    main.Append(Entrance(effect, step[i].Target, i == 0 ? "clickEffect" : "withEffect", id));
                }
                main.Append("</p:childTnLst></p:cTn></p:par></p:childTnLst></p:cTn></p:par>");
            }
            var build = new StringBuilder();
            foreach (var (target, kind) in things.GroupBy(t => t.Target.Id).Select(g => (g.First().Target, g.First().Kind)))
            {
                build.Append(kind switch
                {
                    "sp" when byItem && things.Count(t => t.Target.Id == target.Id) > 1 => $"<p:bldP spid=\"{target.Id}\" grpId=\"0\" build=\"p\"/>",
                    "sp" => $"<p:bldP spid=\"{target.Id}\" grpId=\"0\" animBg=\"1\"/>",
                    "chart" => $"<p:bldGraphic spid=\"{target.Id}\" grpId=\"0\"><p:bldAsOne/></p:bldGraphic>",
                    _ => "",
                });
            }
            return "<p:timing><p:tnLst><p:par><p:cTn id=\"1\" dur=\"indefinite\" restart=\"never\" nodeType=\"tmRoot\"><p:childTnLst>"
                + "<p:seq concurrent=\"1\" nextAc=\"seek\"><p:cTn id=\"2\" dur=\"indefinite\" nodeType=\"mainSeq\"><p:childTnLst>" + main + "</p:childTnLst></p:cTn>"
                + "<p:prevCondLst><p:cond evt=\"onPrev\" delay=\"0\"><p:tgtEl><p:sldTgt/></p:tgtEl></p:cond></p:prevCondLst>"
                + "<p:nextCondLst><p:cond evt=\"onNext\" delay=\"0\"><p:tgtEl><p:sldTgt/></p:tgtEl></p:cond></p:nextCondLst></p:seq>"
                + "</p:childTnLst></p:cTn></p:par></p:tnLst>" + (build.Length > 0 ? $"<p:bldLst>{build}</p:bldLst>" : "") + "</p:timing>";
        }

        /// <summary>One entrance: the shape appears, with its effect's motion.</summary>
        private static string Entrance(string effect, Target t, string node, int[] id)
        {
            var (preset, subtype) = effect switch
            {
                "fly" => (2, 4), "zoom" => (23, 16), "wipe" => (22, 8), "dissolve" => (9, 0), "blinds" => (3, 10), "wheel" => (21, 1), "circle" => (6, 16), _ => (10, 0),
            };
            var tgt = t.Paragraph is { } p ? $"<p:spTgt spid=\"{t.Id}\"><p:txEl><p:pRg st=\"{p}\" end=\"{p}\"/></p:txEl></p:spTgt>" : $"<p:spTgt spid=\"{t.Id}\"/>";
            var effectId = ++id[0];
            var inv = CultureInfo.InvariantCulture;
            var sb = new StringBuilder();
            sb.Append(inv, $"<p:par><p:cTn id=\"{effectId}\" presetID=\"{preset}\" presetClass=\"entr\" presetSubtype=\"{subtype}\" fill=\"hold\" grpId=\"0\" nodeType=\"{node}\"><p:stCondLst><p:cond delay=\"0\"/></p:stCondLst><p:childTnLst>");
            sb.Append(inv, $"<p:set><p:cBhvr><p:cTn id=\"{++id[0]}\" dur=\"1\" fill=\"hold\"><p:stCondLst><p:cond delay=\"0\"/></p:stCondLst></p:cTn><p:tgtEl>{tgt}</p:tgtEl><p:attrNameLst><p:attrName>style.visibility</p:attrName></p:attrNameLst></p:cBhvr><p:to><p:strVal val=\"visible\"/></p:to></p:set>");
            string Filter(string f) => $"<p:animEffect transition=\"in\" filter=\"{f}\"><p:cBhvr><p:cTn id=\"{++id[0]}\" dur=\"500\"/><p:tgtEl>{tgt}</p:tgtEl></p:cBhvr></p:animEffect>";
            string Anim(string attr, string from, string to) =>
                $"<p:anim calcmode=\"lin\" valueType=\"num\"><p:cBhvr additive=\"base\"><p:cTn id=\"{++id[0]}\" dur=\"500\" fill=\"hold\"/><p:tgtEl>{tgt}</p:tgtEl><p:attrNameLst><p:attrName>{attr}</p:attrName></p:attrNameLst></p:cBhvr><p:tavLst><p:tav tm=\"0\"><p:val><p:strVal val=\"{from}\"/></p:val></p:tav><p:tav tm=\"100000\"><p:val><p:strVal val=\"{to}\"/></p:val></p:tav></p:tavLst></p:anim>";
            sb.Append(effect switch
            {
                "fly" => Anim("ppt_x", "#ppt_x", "#ppt_x") + Anim("ppt_y", "1+#ppt_h/2", "#ppt_y"),
                "zoom" => Anim("ppt_w", "0", "#ppt_w") + Anim("ppt_h", "0", "#ppt_h"),
                "wipe" => Filter("wipe(left)"),
                "dissolve" => Filter("dissolve"),
                "blinds" => Filter("blinds(horizontal)"),
                "wheel" => Filter("wheel(1)"),
                "circle" => Filter("circle(in)"),
                _ => Filter("fade"),
            });
            return sb.Append("</p:childTnLst></p:cTn></p:par>").ToString();
        }

        /// <summary>A slide's transition, PowerPoint's own by name; empty for none.</summary>
        private static string TransitionXml(string name, string speed)
        {
            var inner = name switch
            {
                "fade" => "<p:fade/>",
                "push" => "<p:push dir=\"u\"/>",
                "wipe" => "<p:wipe dir=\"r\"/>",
                "split" => "<p:split orient=\"vert\" dir=\"out\"/>",
                "cover" => "<p:cover dir=\"l\"/>",
                "uncover" => "<p:pull dir=\"l\"/>",
                "zoom" => "<p:zoom dir=\"in\"/>",
                "dissolve" => "<p:dissolve/>",
                "blinds" => "<p:blinds dir=\"horz\"/>",
                "checker" => "<p:checker dir=\"horz\"/>",
                "circle" => "<p:circle/>",
                "diamond" => "<p:diamond/>",
                "wheel" => "<p:wheel spokes=\"4\"/>",
                "comb" => "<p:comb dir=\"horz\"/>",
                "bars" => "<p:randomBar dir=\"horz\"/>",
                _ => "",
            };
            return inner.Length == 0 ? "" : $"<p:transition spd=\"{(speed is "slow" or "fast" ? speed : "med")}\">{inner}</p:transition>";
        }
    }

    /// <summary>
    /// A slide's own motion, read from a file: its transition by PowerPoint's name (the ones the deck knows; others are left to the file,
    /// which keeps them while the slide is not changed) and its entrance animation (the effect of the first one the deck knows, and
    /// whether the points come one at a time), so a slide changed here keeps how it came in.
    /// </summary>
    private static void ReadMotion(XElement root, DeckSlide slide)
    {
        if (root.Descendants(P + "transition").FirstOrDefault()?.Elements().FirstOrDefault(e => e.Name.Namespace == P) is { } t)
        {
            slide.Transition = t.Name.LocalName switch
            {
                "fade" => "fade", "push" => "push", "wipe" => "wipe", "split" => "split", "cover" => "cover", "pull" => "uncover", "zoom" => "zoom", "dissolve" => "dissolve",
                "blinds" => "blinds", "checker" => "checker", "circle" => "circle", "diamond" => "diamond", "wheel" => "wheel", "comb" => "comb", "randomBar" => "bars", _ => null,
            };
        }
        var entrances = root.Descendants(P + "cTn").Where(c => (string?)c.Attribute("presetClass") == "entr" && int.TryParse((string?)c.Attribute("presetID"), CultureInfo.InvariantCulture, out _)).ToList();
        if (entrances.Count == 0)
        {
            return;
        }
        string? Effect(XElement c) => (string?)c.Attribute("presetID") switch
        {
            "10" => "fade", "2" => "fly", "23" or "53" => "zoom", "22" => "wipe", "9" => "dissolve", "3" => "blinds", "21" => "wheel", "6" => "circle", _ => null,
        };
        if (entrances.Select(Effect).FirstOrDefault(e => e is not null) is { } effect)
        {
            slide.Animation = effect;
            // Several clicks (or one for a paragraph of a shape): the points come one at a time.
            slide.Build = entrances.Count(c => (string?)c.Attribute("nodeType") == "clickEffect") > 1 ? "items" : "together";
        }
    }
}
