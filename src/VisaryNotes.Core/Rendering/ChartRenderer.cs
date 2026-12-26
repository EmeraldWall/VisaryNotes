using System.Globalization;
using System.Net;
using System.Text;
using VisaryNotes.Core.Documents;

namespace VisaryNotes.Core.Rendering;

/// <summary>Draws a chart as SVG in points, at the size it has on the slide, so its text is never stretched.</summary>
public static class ChartRenderer
{
    private const string Ink = "#404040", Grid = "#D4D4D4";

    public static string Draw(Chart c, double width, double height)
    {
        width = Math.Max(80, width);
        height = Math.Max(60, height);
        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"<svg viewBox=\"0 0 {width:0.#} {height:0.#}\" font-family=\"sans-serif\" fill=\"{Ink}\">");
        var font = Math.Clamp(Math.Min(width, height) / 22, 8, 18);
        var top = font * 0.6;
        if (c.Title.Length > 0)
        {
            Text(sb, width / 2, top + font * 1.3, font * 1.3, "middle", Fit(c.Title, width / (font * 0.72)));
            top += font * 2.4;
        }
        var bottom = height - font * 0.5;
        if (c.ShowLegend)
        {
            Legend(c, sb, width, bottom, font);
            bottom -= font * 1.9;
        }
        if (c.Kind is ChartKind.Pie or ChartKind.Doughnut) Pie(c, sb, width, top, bottom, font);
        else if (c.Kind == ChartKind.Bar) Bars(c, sb, width, top, bottom, font);
        else Upright(c, sb, width, top, bottom, font);
        return sb.Append("</svg>").ToString();
    }

    private static void Text(StringBuilder sb, double x, double y, double size, string anchor, string text, string? colour = null) =>
        sb.Append(CultureInfo.InvariantCulture, $"<text x=\"{x:0.#}\" y=\"{y:0.#}\" font-size=\"{size:0.#}\" text-anchor=\"{anchor}\"{(colour is null ? "" : $" fill=\"{colour}\"")}>").Append(WebUtility.HtmlEncode(text)).Append("</text>");

    private static string Fit(string text, double chars) => text.Length <= chars || chars < 3 ? text : text[..Math.Max(1, (int)chars - 1)].TrimEnd() + "\u2026";

    private static void Legend(Chart c, StringBuilder sb, double width, double y, double font)
    {
        var pie = c.Kind is ChartKind.Pie or ChartKind.Doughnut;
        var items = pie ? c.PointColors.Select((p, i) => (Name: c.Categories.ElementAtOrDefault(i) ?? $"{i + 1}", Color: p)).ToList() : c.Series.Select(s => (s.Name, s.Color)).ToList();
        var each = Math.Max(4, (width / items.Count / (font * 0.55)) - 3);
        items = items.Select(i => (Fit(i.Name, each), i.Color)).ToList();
        var total = items.Sum(i => i.Name.Length * font * 0.55 + font * 1.9);
        var x = Math.Max(4, (width - total) / 2);
        foreach (var (name, colour) in items)
        {
            sb.Append(CultureInfo.InvariantCulture, $"<rect x=\"{x:0.#}\" y=\"{y - font * 0.8:0.#}\" width=\"{font * 0.8:0.#}\" height=\"{font * 0.8:0.#}\" fill=\"{colour}\"/>");
            Text(sb, x + font * 1.1, y, font, "start", name);
            x += name.Length * font * 0.55 + font * 1.9;
        }
    }

    /// <summary>A scale of round numbers that holds every value and starts from zero.</summary>
    private static (double Low, double High, double Step) Scale(Chart c, int points)
    {
        double low = 0, high = 0;
        if (c.Percent)
            return (0, 1, 0.25);
        if (c.Stacked)
            for (var i = 0; i < points; i++)
            {
                high = Math.Max(high, c.Series.Sum(s => Math.Max(0, s.Values.ElementAtOrDefault(i) ?? 0)));
                low = Math.Min(low, c.Series.Sum(s => Math.Min(0, s.Values.ElementAtOrDefault(i) ?? 0)));
            }
        else
            foreach (var v in c.Series.SelectMany(s => s.Values).OfType<double>())
                (low, high) = (Math.Min(low, v), Math.Max(high, v));
        return Round(low, high);
    }

    private static (double, double, double) Round(double low, double high)
    {
        if (high - low <= 0 || !double.IsFinite(high - low))
            high = low + 1;
        var rough = (high - low) / 5;
        var unit = Math.Pow(10, Math.Floor(Math.Log10(rough)));
        var step = unit * (rough / unit <= 1 ? 1 : rough / unit <= 2 ? 2 : rough / unit <= 5 ? 5 : 10);
        return (Math.Floor(low / step) * step, Math.Ceiling(high / step) * step, step);
    }

    private static string Tick(Chart c, double v) => c.Percent ? NumberFormat.Format(v, "0%") : c.Shown(Math.Abs(v) < 1e-12 ? 0 : v);

    private static double Share(Chart c, int i, double v) => !c.Percent ? v : c.Series.Sum(s => Math.Abs(s.Values.ElementAtOrDefault(i) ?? 0)) is > 0 and var sum ? v / sum : 0;

    private static void Upright(Chart c, StringBuilder sb, double width, double top, double bottom, double font)
    {
        var points = Math.Max(1, c.Series.Max(s => s.Values.Count));
        var (low, high, step) = Scale(c, points);
        var (xLow, xHigh, xStep) = (0.0, 0.0, 0.0);
        if (c.Kind == ChartKind.Scatter)
        {
            var xs = c.Series.SelectMany(s => s.X ?? []).OfType<double>().ToList();
            (xLow, xHigh, xStep) = Round(Math.Min(0, xs.DefaultIfEmpty(0).Min()), xs.DefaultIfEmpty(points).Max());
        }
        var ticks = Enumerable.Range(0, (int)Math.Min(12, Math.Round((high - low) / step)) + 1).Select(i => low + i * step).ToList();
        var left = font * 0.8 + ticks.Max(t => Tick(c, t).Length) * font * 0.58;
        var right = width - font;
        bottom -= font * 1.8;
        double Y(double v) => bottom - (v - low) / (high - low) * (bottom - top);
        foreach (var t in ticks)
        {
            sb.Append(CultureInfo.InvariantCulture, $"<path d=\"M{left:0.#} {Y(t):0.#}H{right:0.#}\" stroke=\"{(Math.Abs(t) < 1e-9 ? "#8A8A8A" : Grid)}\" stroke-width=\".75\"/>");
            Text(sb, left - font * 0.4, Y(t) + font * 0.35, font, "end", Tick(c, t));
        }
        var slot = (right - left) / points;
        double X(ChartSeries s, int i) => c.Kind == ChartKind.Scatter ? left + ((s.X?.ElementAtOrDefault(i) ?? i + 1) - xLow) / (xHigh - xLow) * (right - left) : left + slot * (i + 0.5);
        if (c.Kind == ChartKind.Scatter)
        {
            for (var v = xLow; v <= xHigh + xStep / 2; v += xStep)
                Text(sb, left + (v - xLow) / (xHigh - xLow) * (right - left), bottom + font * 1.4, font, "middle", NumberFormat.Plain(v));
        }
        else
        {
            var every = Math.Max(1, (int)Math.Ceiling(font * 2.6 / slot));
            for (var i = 0; i < points; i += every)
                Text(sb, left + slot * (i + 0.5), bottom + font * 1.4, font, "middle", Fit(c.Categories.ElementAtOrDefault(i) ?? $"{i + 1}", slot * every / (font * 0.58)));
        }

        var bar = slot * 0.7 / (c.Stacked ? 1 : c.Series.Count);
        var up = new double[points];
        var down = new double[points];
        for (var n = 0; n < c.Series.Count; n++)
        {
            var s = c.Series[n];
            var line = new StringBuilder();
            var area = new List<(double X, double Top, double Base)>();
            for (var i = 0; i < s.Values.Count; i++)
            {
                if (s.Values[i] is not { } raw)
                {
                    line.Append(' ');
                    continue;
                }
                var v = Share(c, i, raw);
                var from = !c.Stacked ? 0 : v >= 0 ? up[i] : down[i];
                if (c.Stacked)
                {
                    if (v >= 0) up[i] += v;
                    else down[i] += v;
                }
                var (y0, y1) = (Y(Math.Clamp(from, low, high)), Y(Math.Clamp(from + v, low, high)));
                if (c.Kind == ChartKind.Column)
                {
                    var x = left + slot * i + slot * 0.15 + (c.Stacked ? 0 : bar * n);
                    sb.Append(CultureInfo.InvariantCulture, $"<rect x=\"{x:0.#}\" y=\"{Math.Min(y0, y1):0.#}\" width=\"{Math.Max(0.5, bar * 0.94):0.#}\" height=\"{Math.Abs(y1 - y0):0.#}\" fill=\"{s.Color}\"/>");
                    if (c.ShowValues && bar > font)
                        Text(sb, x + bar / 2, c.Stacked ? (y0 + y1) / 2 + font * 0.35 : y1 - font * 0.3, font * 0.9, "middle", c.Shown(raw));
                    continue;
                }
                line.Append(line.Length == 0 || line[^1] == ' ' ? 'M' : 'L').Append(CultureInfo.InvariantCulture, $"{X(s, i):0.#} {y1:0.#}");
                area.Add((X(s, i), y1, y0));
                if (c.Kind == ChartKind.Scatter || c.Kind == ChartKind.Line && points <= 24)
                    sb.Append(CultureInfo.InvariantCulture, $"<circle cx=\"{X(s, i):0.#}\" cy=\"{y1:0.#}\" r=\"{font * 0.25:0.#}\" fill=\"{s.Color}\"/>");
                if (c.ShowValues && points <= 16)
                    Text(sb, X(s, i), y1 - font * 0.6, font * 0.9, "middle", c.Shown(raw));
            }
            if (c.Kind == ChartKind.Area && area.Count > 0)
                sb.Append("<path d=\"M").AppendJoin('L', area.Select(a => FormattableString.Invariant($"{a.X:0.#} {a.Top:0.#}"))).Append('L').AppendJoin('L', area.AsEnumerable().Reverse().Select(a => FormattableString.Invariant($"{a.X:0.#} {a.Base:0.#}")))
                  .Append(CultureInfo.InvariantCulture, $"Z\" fill=\"{s.Color}\" opacity=\".8\"/>");
            else if (c.Kind == ChartKind.Line)
                sb.Append("<path d=\"").Append(line).Append(CultureInfo.InvariantCulture, $"\" fill=\"none\" stroke=\"{s.Color}\" stroke-width=\"{font * 0.2:0.#}\" stroke-linejoin=\"round\"/>");
        }
    }

    private static void Bars(Chart c, StringBuilder sb, double width, double top, double bottom, double font)
    {
        var points = Math.Max(1, c.Series.Max(s => s.Values.Count));
        var (low, high, step) = Scale(c, points);
        var names = Enumerable.Range(0, points).Select(i => c.Categories.ElementAtOrDefault(i) ?? $"{i + 1}").ToList();
        var left = Math.Min(width * 0.35, font + names.Max(n => n.Length) * font * 0.58);
        var right = width - font * 1.5;
        bottom -= font * 1.8;
        double X(double v) => left + (v - low) / (high - low) * (right - left);
        for (var t = low; t <= high + step / 2; t += step)
        {
            sb.Append(CultureInfo.InvariantCulture, $"<path d=\"M{X(t):0.#} {top:0.#}V{bottom:0.#}\" stroke=\"{(Math.Abs(t) < 1e-9 ? "#8A8A8A" : Grid)}\" stroke-width=\".75\"/>");
            Text(sb, X(t), bottom + font * 1.4, font, "middle", Tick(c, t));
        }
        // The first category is at the bottom, as in the file.
        var slot = (bottom - top) / points;
        var bar = slot * 0.7 / (c.Stacked ? 1 : c.Series.Count);
        for (var i = 0; i < points; i++)
        {
            var at = bottom - slot * (i + 1);
            Text(sb, left - font * 0.4, at + slot / 2 + font * 0.35, font, "end", Fit(names[i], left / (font * 0.55)));
            double up = 0, down = 0;
            for (var n = 0; n < c.Series.Count; n++)
            {
                if (c.Series[n].Values.ElementAtOrDefault(i) is not { } raw)
                    continue;
                var v = Share(c, i, raw);
                var from = !c.Stacked ? 0 : v >= 0 ? up : down;
                if (v >= 0) up += v;
                else down += v;
                var (x0, x1) = (X(from), X(from + v));
                var y = c.Stacked ? at + slot * 0.15 : at + slot * 0.85 - bar * (n + 1);
                sb.Append(CultureInfo.InvariantCulture, $"<rect x=\"{Math.Min(x0, x1):0.#}\" y=\"{y:0.#}\" width=\"{Math.Abs(x1 - x0):0.#}\" height=\"{Math.Max(0.5, bar * 0.94):0.#}\" fill=\"{c.Series[n].Color}\"/>");
                if (c.ShowValues && bar > font * 0.9)
                    Text(sb, c.Stacked ? (x0 + x1) / 2 : x1 - font * 0.3, y + bar / 2 + font * 0.35, font * 0.9, c.Stacked ? "middle" : "end", c.Shown(raw), "#FFFFFF");
            }
        }
    }

    private static void Pie(Chart c, StringBuilder sb, double width, double top, double bottom, double font)
    {
        var values = c.Series[0].Values.Select(v => Math.Max(0, v ?? 0)).ToList();
        var total = values.Sum();
        if (total <= 0)
            return;
        var r = Math.Max(4, Math.Min(width, bottom - top) / 2 - font * 0.5);
        var (cx, cy) = (width / 2, (top + bottom) / 2);
        var angle = -Math.PI / 2;
        for (var i = 0; i < values.Count; i++)
        {
            var part = values[i] / total;
            if (part <= 0)
                continue;
            var end = angle + part * Math.PI * 2;
            var colour = c.PointColors.ElementAtOrDefault(i) ?? "#888888";
            if (part > 0.9999)
                sb.Append(CultureInfo.InvariantCulture, $"<circle cx=\"{cx:0.#}\" cy=\"{cy:0.#}\" r=\"{r:0.#}\" fill=\"{colour}\"/>");
            else
                sb.Append(CultureInfo.InvariantCulture, $"<path d=\"M{cx:0.#} {cy:0.#}L{cx + r * Math.Cos(angle):0.##} {cy + r * Math.Sin(angle):0.##}A{r:0.#} {r:0.#} 0 {(part > 0.5 ? 1 : 0)} 1 {cx + r * Math.Cos(end):0.##} {cy + r * Math.Sin(end):0.##}Z\" fill=\"{colour}\" stroke=\"#fff\" stroke-width=\"1\"/>");
            if (part > 0.05)
                Text(sb, cx + r * 0.68 * Math.Cos((angle + end) / 2), cy + r * 0.68 * Math.Sin((angle + end) / 2) + font * 0.35, font, "middle", NumberFormat.Format(part, "0%"),
                    colour.Length == 7 && ThemeColours.IsLight(colour[1..]) ? "#1A1A1A" : "#FFFFFF");
            angle = end;
        }
        if (c.Kind == ChartKind.Doughnut)
            sb.Append(CultureInfo.InvariantCulture, $"<circle cx=\"{cx:0.#}\" cy=\"{cy:0.#}\" r=\"{r * 0.45:0.#}\" fill=\"#fff\"/>");
    }
}
