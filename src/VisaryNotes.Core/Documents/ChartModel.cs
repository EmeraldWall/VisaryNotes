using System.Globalization;
using System.Xml.Linq;

namespace VisaryNotes.Core.Documents;

public enum ChartKind { Column, Bar, Line, Area, Pie, Doughnut, Scatter }

public sealed record ChartSeries(string Name, IReadOnlyList<double?> Values, string Color, IReadOnlyList<double?>? X = null);

/// <summary>A chart by the numbers saved in the file, enough to draw it and to show it as a table.</summary>
public sealed class Chart
{
    public ChartKind Kind { get; init; }
    public bool Stacked { get; init; }
    public bool Percent { get; init; }
    public string Title { get; init; } = "";
    public string Format { get; init; } = NumberFormat.General;
    public bool ShowValues { get; init; }
    public bool ShowLegend { get; init; }
    public List<string> Categories { get; } = [];
    public List<ChartSeries> Series { get; } = [];
    /// <summary>The colours of the slices of a pie.</summary>
    public List<string> PointColors { get; } = [];

    public string Shown(double value) => NumberFormat.Format(value, Format);

    /// <summary>The numbers as a table: a row for each category, a column for each series.</summary>
    public TableBlock ToTable()
    {
        static TableCell Cell(string text, bool header = false) => new() { IsHeader = header, Blocks = { new Paragraph { Runs = { new Run(text, TextStyle.Plain) } } } };
        var table = new TableBlock();
        table.Rows.Add([Cell("", true), .. Series.Select((s, i) => Cell(s.Name.Length > 0 ? s.Name : $"Series {i + 1}", true))]);
        for (var i = 0; i < Math.Min(200, Series.Max(s => s.Values.Count)); i++)
            table.Rows.Add([Cell(i < Categories.Count ? Categories[i] : Series[0].X?.ElementAtOrDefault(i) is { } x ? NumberFormat.Plain(x) : (i + 1).ToString(CultureInfo.InvariantCulture)),
                .. Series.Select(s => Cell(s.Values.ElementAtOrDefault(i) is { } v ? Shown(v) : ""))]);
        return table;
    }

    private static readonly XNamespace C = "http://schemas.openxmlformats.org/drawingml/2006/chart";
    private static readonly XNamespace A = OfficePackage.A;

    /// <summary>Reads a chart part (ECMA-376 part 1, 21.2), or returns null for a kind that is not drawn.</summary>
    internal static Chart? Read(XElement? root, ThemeColours theme, Func<XElement?, string?> colour)
    {
        var chart = root?.Element(C + "chart");
        var plot = chart?.Element(C + "plotArea");
        var group = plot?.Elements().FirstOrDefault(e => e.Name.Namespace == C && e.Element(C + "ser") is not null);
        if (chart is null || group is null)
            return null;
        var name = group.Name.LocalName;
        ChartKind? kind = name switch
        {
            "barChart" or "bar3DChart" => Value(group.Element(C + "barDir")) == "bar" ? ChartKind.Bar : ChartKind.Column,
            "lineChart" or "line3DChart" => ChartKind.Line,
            "areaChart" or "area3DChart" => ChartKind.Area,
            "pieChart" or "pie3DChart" or "ofPieChart" => ChartKind.Pie,
            "doughnutChart" => ChartKind.Doughnut,
            "scatterChart" => ChartKind.Scatter,
            _ => null
        };
        if (kind is null)
            return null;
        // A second kind in the same chart, such as a line over columns, is drawn like the first so no series is lost.
        var series = plot!.Elements().Where(e => e.Name.Namespace == C).SelectMany(e => e.Elements(C + "ser")).Take(24).ToList();
        var grouping = Value(group.Element(C + "grouping"));
        var labels = series.Select(s => s.Element(C + "dLbls")).Append(group.Element(C + "dLbls")).OfType<XElement>().ToList();
        var title = string.Concat(chart.Element(C + "title")?.Descendants(A + "t").Select(t => t.Value) ?? []);
        if (title.Length == 0 && series.Count == 1 && Value(chart.Element(C + "autoTitleDeleted")) is not ("1" or "true"))
            title = NameOf(series[0]);
        var made = new Chart
        {
            Kind = kind.Value,
            Stacked = grouping is "stacked" or "percentStacked",
            Percent = grouping == "percentStacked",
            Title = title,
            Format = series.Select(s => (string?)s.Element(C + "val")?.Descendants(C + "formatCode").FirstOrDefault()).FirstOrDefault(f => !string.IsNullOrEmpty(f)) ?? NumberFormat.General,
            ShowValues = labels.Any(l => Value(l.Element(C + "showVal")) is "1" or "true" || Value(l.Element(C + "showPercent")) is "1" or "true"),
            ShowLegend = chart.Element(C + "legend") is not null && (series.Count > 1 || kind is ChartKind.Pie or ChartKind.Doughnut)
        };
        for (var i = 0; i < series.Count; i++)
        {
            var s = series[i];
            var paint = s.Element(C + "spPr");
            var own = colour(paint?.Element(A + "solidFill")?.Elements().FirstOrDefault() ?? paint?.Element(A + "ln")?.Element(A + "solidFill")?.Elements().FirstOrDefault());
            var values = Numbers(s.Element(C + "val") ?? s.Element(C + "yVal"));
            if (values.Count == 0)
                continue;
            made.Series.Add(new ChartSeries(NameOf(s), values, own ?? "#" + theme["accent" + (i % 6 + 1)], kind == ChartKind.Scatter ? Numbers(s.Element(C + "xVal")) : null));
            if (made.Categories.Count == 0 && kind != ChartKind.Scatter)
                made.Categories.AddRange(Texts(s.Element(C + "cat")));
        }
        if (made.Series.Count == 0)
            return null;
        for (var i = 0; i < made.Series[0].Values.Count; i++)
        {
            var point = series[0].Elements(C + "dPt").FirstOrDefault(d => Value(d.Element(C + "idx")) == i.ToString(CultureInfo.InvariantCulture));
            made.PointColors.Add(colour(point?.Element(C + "spPr")?.Element(A + "solidFill")?.Elements().FirstOrDefault()) ?? "#" + theme["accent" + (i % 6 + 1)]);
        }
        return made;
    }

    private static string? Value(XElement? e) => (string?)e?.Attribute("val");

    private static string NameOf(XElement series) =>
        (series.Element(C + "tx")?.Descendants(C + "pt").Select(p => p.Element(C + "v")?.Value).FirstOrDefault() ?? series.Element(C + "tx")?.Element(C + "v")?.Value ?? "").Trim();

    private static List<(int At, string Text)> Points(XElement? source, out int count)
    {
        // Categories may have several levels; the innermost names the points.
        var cache = source?.Descendants().FirstOrDefault(e => e.Name.LocalName is "numCache" or "strCache" or "numLit" or "strLit") ?? source?.Descendants(C + "lvl").FirstOrDefault();
        var points = cache?.Elements(C + "pt").Select(p => (At: int.TryParse((string?)p.Attribute("idx"), out var i) ? i : -1, Text: p.Element(C + "v")?.Value ?? "")).Where(p => p.At is >= 0 and < 2000).ToList() ?? [];
        count = points.Count == 0 ? 0 : points.Max(p => p.At) + 1;
        return points;
    }

    private static List<double?> Numbers(XElement? source)
    {
        var list = new List<double?>();
        var points = Points(source, out var count);
        for (var i = 0; i < count; i++) list.Add(null);
        foreach (var (at, text) in points)
            if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v))
                list[at] = v;
        return list;
    }

    private static List<string> Texts(XElement? source)
    {
        var points = Points(source, out var count);
        var list = Enumerable.Repeat("", count).ToList();
        var format = source?.Descendants(C + "formatCode").FirstOrDefault()?.Value;
        foreach (var (at, text) in points)
            list[at] = format is not null && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? NumberFormat.Format(v, format) : text;
        return list;
    }
}
