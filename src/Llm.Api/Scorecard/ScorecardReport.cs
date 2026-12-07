// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Globalization;
using Llm.Api.Compliance;
using Llm.Api.Decks;
using Llm.Api.Reports;

using Branding;
namespace Llm.Api.Scorecard;

/// <summary>
/// A measured week as files: a slide deck to show it, and a workbook whose scores are formulas over the week's numbers,
/// floors, targets, weights and bands, so a reader can check them and try others. Both are about the whole scope: no person.
/// </summary>
public sealed class ScorecardReport(Card card, IReadOnlyList<HistoryPoint> history, string scope, DateTimeOffset made, string? madeBy)
{
    private const int Rows = 12;
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private static string Title => $"{Brand.Product} scorecard";

    private string WeekText => $"Week of {card.Week.ToString("d MMM yyyy", Inv)}";

    public IResult File(string format)
    {
        if (format == "xlsx")
        {
            return ReportFiles.Result(Document(), "xlsx", "scorecard-" + scope)!;
        }
        var name = $"{ReportFiles.Safe("scorecard-" + scope)}-{card.Week.ToString("yyyyMMdd", Inv)}.pptx";
        return new MarkedFile(Deck, "application/vnd.openxmlformats-officedocument.presentationml.presentation", name, "pptx");
    }

    private static string DomainName(string key) => KpiCatalog.Domains.FirstOrDefault(d => d.Key == key)?.Name ?? key;

    private static string BandText(string band) => band switch
    {
        KpiCatalog.OnTrack => "On track",
        KpiCatalog.AtRisk => "At risk",
        KpiCatalog.OffTrack => "Off track",
        _ => "No data",
    };

    private static string SourceText(CardKpi k) => k.Source switch
    {
        KpiCatalog.Pulse => "Weekly pulse",
        KpiCatalog.Entered => k.EnteredBy is { Length: > 0 } by ? $"Typed by {by}" : "Typed or imported",
        _ => "Measured",
    };

    private static string Number(double v) => v.ToString(Math.Abs(v) >= 100 ? "#,##0" : "0.##", Inv);

    private static string Amount(double? value, string unit) => value is not { } v ? "No data" : unit == "%" ? Number(v) + "%" : $"{Number(v)} {unit}".TrimEnd();

    private static string Points(double? score) => score is { } s ? s.ToString("0", Inv) : "—";

    private static string Share(double part) => (part * 100).ToString("0", Inv) + "%";

    private List<CardKpi> Behind() => [.. card.Kpis.Where(k => k.Weight > 0 && k.Band is KpiCatalog.AtRisk or KpiCatalog.OffTrack).OrderBy(k => k.Score).ThenByDescending(k => k.Weight)];

    private byte[] Deck(string? label)
    {
        var scored = card.Kpis.Where(k => k.Weight > 0 && k.Score is not null).ToList();
        var gates = card.Score.Domains.SelectMany(d => d.Gates.Select(why => $"{DomainName(d.Domain)}: {why}")).ToList();
        var slides = new List<DeckSlide>
        {
            new() { Layout = "title", Title = Title, Subtitle = string.Join(" · ", new[] { scope, WeekText, label }.Where(x => x is not null)) },
            new()
            {
                Layout = "stats", Title = "The week",
                Items =
                [
                    new() { Value = Points(card.Score.Score), Title = "Score of 100", Text = BandText(card.Score.Band) },
                    new() { Value = Share(card.Score.Covered), Title = "Measured", Text = "Share of what is scored that has a number" },
                    new() { Value = $"{scored.Count(k => k.Band == KpiCatalog.OnTrack)} of {scored.Count}", Title = "On track", Text = "KPIs with a number" },
                    new() { Value = gates.Count.ToString(Inv), Title = "Gates", Text = gates.Count == 0 ? "Nothing forces it off track" : "Off track whatever the numbers" },
                ],
            },
        };
        foreach (var part in gates.Chunk(DeckModel.MostPoints))
        {
            slides.Add(new DeckSlide { Layout = "bullets", Title = "Gates", Bullets = [.. part] });
        }
        slides.Add(new DeckSlide
        {
            Layout = "table", Title = "Domains",
            Table = new DeckTable
            {
                Columns = ["Domain", "Score", "Band", "Measured", "Weight"],
                Rows = [.. card.Score.Domains.Select(d => new List<string>
                {
                    DomainName(d.Domain), Points(d.Score), BandText(d.Band), Share(d.Covered), Number(card.DomainWeights.GetValueOrDefault(d.Domain)),
                })],
            },
        });
        if (card.Score.Domains.Any(d => d.Score is not null))
        {
            slides.Add(new DeckSlide
            {
                Layout = "chart", Title = "Domain scores",
                Chart = new DeckChart
                {
                    Type = "hbar", Categories = [.. card.Score.Domains.Select(d => DomainName(d.Domain))],
                    Series = [new() { Name = "Score", Values = [.. card.Score.Domains.Select(d => d.Score)] }],
                },
            });
        }
        if (history.Count > 1)
        {
            slides.Add(new DeckSlide
            {
                Layout = "chart", Title = "Trend",
                Chart = new DeckChart
                {
                    Type = "line", Categories = [.. history.Select(h => h.Week.ToString("d MMM", Inv))],
                    Series = [new() { Name = "Score", Values = [.. history.Select(h => h.Score)] }],
                },
            });
        }
        foreach (var domain in KpiCatalog.Domains)
        {
            var pages = card.Kpis.Where(k => k.Domain == domain.Key && k.Weight > 0).Chunk(Rows).ToList();
            for (var i = 0; i < pages.Count; i++)
            {
                slides.Add(new DeckSlide
                {
                    Layout = "table", Title = i == 0 ? domain.Name : domain.Name + " (continued)",
                    Table = new DeckTable
                    {
                        Columns = ["KPI", "Value", "Target", "Score", "Band", "From"],
                        Rows = [.. pages[i].Select(k => new List<string>
                        {
                            k.Name, Amount(k.Value, k.Unit), Amount(k.Target, k.Unit), Points(k.Score), BandText(k.Band), SourceText(k),
                        })],
                    },
                    Notes = string.Join("\n", pages[i].Select(k => $"{k.Name}: {k.Description}")),
                });
            }
        }
        var behind = Behind().Take(DeckModel.MostPoints).Select(k => $"{k.Name} ({Amount(k.Value, k.Unit)}, target {Amount(k.Target, k.Unit)}): {k.Advice ?? "agree who looks at it, and what would move it."}").ToList();
        if (behind.Count > 0)
        {
            slides.Add(new DeckSlide { Layout = "bullets", Title = "What to do", Bullets = behind });
        }
        slides.Add(new DeckSlide
        {
            Layout = "bullets", Title = "How it is scored",
            Bullets =
            [
                "A KPI scores 0 at its floor and 100 at its target, straight in between.",
                "A domain is the weighted average of its KPIs that have a number; the whole, of its domains.",
                "What has no number is left out: never counted as zero, never guessed.",
                $"On track from {Number(card.OnTrack)}, at risk from {Number(card.AtRisk)}, off track below.",
                "A gate marks its domain and the whole off track whatever the numbers say.",
            ],
        });
        // The label is on the title slide and, as its footer, on the others.
        return DeckPptx.Build($"{Title}, {scope}, {WeekText}", [.. slides.Select(DeckModel.Clean)], new Dictionary<Guid, DeckImage>(), null, made,
            new DeckLook { Design = "arena", Footer = label, Numbers = true });
    }

    /// <summary>The workbook: "KPIs" holds the numbers and works out each score; "Domains" and "Overall" are worked out from it.</summary>
    public ReportDocument Document()
    {
        // Sheet rows start under the header, at 2.
        var kpis = card.Kpis.Select((k, i) =>
        {
            var r = i + 2;
            var counted = k.Score is not null && k.Weight > 0;
            var score = KpiCatalog.Score(k.Value, k.Floor, k.Target);
            return new object?[]
            {
                DomainName(k.Domain), k.Name, k.Unit, k.Value, k.Floor, k.Target, k.Weight,
                new ReportFormula($"IF(ISNUMBER(D{r}),IF(E{r}=F{r},IF(D{r}>=F{r},100,0),MAX(0,MIN(1,(D{r}-E{r})/(F{r}-E{r})))*100),\"\")", score),
                new ReportFormula($"IF(ISNUMBER(H{r}),H{r}*G{r},0)", counted ? score!.Value * k.Weight : 0d),
                new ReportFormula($"IF(ISNUMBER(H{r}),G{r},0)", counted ? k.Weight : 0d),
                SourceText(k), k.Sample, k.Description,
            };
        }).ToList();
        var last = Math.Max(2, kpis.Count + 1);
        var end = card.Score.Domains.Count + 1;
        // "Overall": B2 score, B3 band, B4 on track from, B5 at risk from, B6 gates.
        string BandOf(string score, string gates) =>
            $"IF({gates}>0,\"Off track\",IF(ISNUMBER({score}),IF({score}>=Overall!$B$4,\"On track\",IF({score}>=Overall!$B$5,\"At risk\",\"Off track\")),\"No data\"))";
        var domains = card.Score.Domains.Select((d, i) =>
        {
            var r = i + 2;
            var mine = card.Kpis.Where(k => k.Domain == d.Domain && k.Weight > 0 && k.Score is not null).ToList();
            var have = mine.Sum(k => k.Weight);
            double? score = have > 0 ? mine.Sum(k => k.Weight * KpiCatalog.Score(k.Value, k.Floor, k.Target)!.Value) / have : null;
            var weight = card.DomainWeights.GetValueOrDefault(d.Domain);
            var of = $"SUMIF(KPIs!$A$2:$A${last},A{r},KPIs!$J$2:$J${last})";
            return new object?[]
            {
                DomainName(d.Domain), weight,
                new ReportFormula($"IF({of}>0,SUMIF(KPIs!$A$2:$A${last},A{r},KPIs!$I$2:$I${last})/{of},\"\")", score),
                new ReportFormula(BandOf($"C{r}", $"E{r}"), BandText(d.Band)),
                d.Gates.Count,
                new ReportFormula($"IF(ISNUMBER(C{r}),C{r}*B{r},0)", score is { } s ? s * weight : 0d),
                new ReportFormula($"IF(ISNUMBER(C{r}),B{r},0)", score is null ? 0d : weight),
            };
        }).ToList();
        var gateRows = card.Score.Domains.SelectMany(d => d.Gates.Select(why => new object?[] { DomainName(d.Domain), why })).ToList();
        var overall = new List<object?[]>
        {
            new object?[] { "Score of 100", new ReportFormula($"IF(SUM(Domains!G2:G{end})>0,SUM(Domains!F2:F{end})/SUM(Domains!G2:G{end}),\"\")", card.Score.Score) },
            new object?[] { "Band", new ReportFormula(BandOf("B2", "B6"), BandText(card.Score.Band)) },
            new object?[] { "On track from", card.OnTrack },
            new object?[] { "At risk from", card.AtRisk },
            new object?[] { "Gates", gateRows.Count },
        };
        var tables = new List<ReportTable>
        {
            new("Overall", [new("What"), new("Value", ReportKind.Fraction)], overall),
            new("Domains",
                [new("Domain"), new("Weight", ReportKind.Fraction), new("Score", ReportKind.Fraction), new("Band"), new("Gates", ReportKind.Number),
                    new("Score x weight", ReportKind.Fraction), new("Weight counted", ReportKind.Fraction)], domains),
            new("KPIs",
                [new("Domain"), new("KPI"), new("Unit"), new("Value", ReportKind.Fraction), new("Floor", ReportKind.Fraction), new("Target", ReportKind.Fraction),
                    new("Weight", ReportKind.Fraction), new("Score", ReportKind.Fraction), new("Score x weight", ReportKind.Fraction),
                    new("Weight counted", ReportKind.Fraction), new("From"), new("Sample", ReportKind.Number), new("What it means")], kpis),
        };
        if (gateRows.Count > 0)
        {
            tables.Add(new("Gates", [new("Domain"), new("Why")], gateRows));
        }
        if (Behind() is { Count: > 0 } behind)
        {
            tables.Add(new("What to do", [new("Domain"), new("KPI"), new("Advice")],
                [.. behind.Select(k => new object?[] { DomainName(k.Domain), k.Name, k.Advice })]));
        }
        tables.Add(new("History",
            [new("Week"), new("Score", ReportKind.Fraction), new("Band"), .. KpiCatalog.Domains.Select(d => new ReportColumn(d.Name, ReportKind.Fraction))],
            [.. history.Select(h => new object?[] { h.Week.ToString("yyyy-MM-dd", Inv), h.Score, BandText(h.Band) }
                .Concat(KpiCatalog.Domains.Select(d => (object?)h.Domains.GetValueOrDefault(d.Key))).ToArray())]));
        var from = KpiCatalog.Start(card.Week);
        return new ReportDocument(Title, $"{scope} · {WeekText}", from, from.AddDays(7), made,
            [
                new("Score of 100", Points(card.Score.Score), BandText(card.Score.Band)),
                new("Measured", Share(card.Score.Covered), "Share of what is scored that has a number"),
                new("As measured", card.MeasuredAt is { } at ? ReportDocument.Day(at) : "Typed, not yet measured", "The floors, targets, weights and bands of that day"),
            ],
            [], tables, madeBy);
    }
}
