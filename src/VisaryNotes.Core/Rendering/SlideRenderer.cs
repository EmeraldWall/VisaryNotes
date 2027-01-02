using System.Globalization;
using System.Net;
using System.Text;
using VisaryNotes.Core.Documents;

namespace VisaryNotes.Core.Rendering;

/// <summary>Draws one slide as it looks, with every shape at its place. The slide is scaled to the screen by the page.</summary>
public static class SlideRenderer
{
    /// <param name="page">The size of the slide, which sizes the text in charts.</param>
    public static string Draw(Slide slide, PageSetup page)
    {
        var sb = new StringBuilder();
        sb.Append("<div class=\"slide-back\" style=\"background:").Append(Esc(slide.Background)).Append("\">");
        if (slide.BackgroundImage is { } back && slide.BackgroundMime is { } backMime)
            Image(sb, back, backMime, "", "width:100%;height:100%;object-fit:cover");
        sb.Append("</div>");
        foreach (var s in slide.Shapes)
            Shape(s, page, sb);
        return sb.ToString();
    }

    private static void Shape(SlideShape s, PageSetup page, StringBuilder sb)
    {
        sb.Append(CultureInfo.InvariantCulture, $"<div class=\"sh\" style=\"left:{s.X:0.##}%;top:{s.Y:0.##}%;width:{s.Width:0.##}%;height:{s.Height:0.##}%");
        if (s.Rotation != 0)
            sb.Append(CultureInfo.InvariantCulture, $";transform:rotate({s.Rotation:0.##}deg)");
        sb.Append("\">");
        Outline(s, sb);
        if (s.Image is { } image)
        {
            var (l, t, r, b) = s.Crop;
            var (w, h) = (Math.Max(0.01, 1 - l - r), Math.Max(0.01, 1 - t - b));
            sb.Append("<div class=\"pic").Append(s.Kind == ShapeKind.Ellipse ? " round" : "").Append("\">");
            Image(sb, image, s.ImageMime!, s.Alt ?? "", FormattableString.Invariant($"position:absolute;width:{100 / w:0.##}%;height:{100 / h:0.##}%;left:{-l / w * 100:0.##}%;top:{-t / h * 100:0.##}%{Flip(s)}"));
            sb.Append("</div>");
        }
        if (s.Table is { } table)
            Table(s, table, sb);
        if (s.Chart is { } chart)
            sb.Append(ChartRenderer.Draw(chart, s.Width / 100 * page.WidthMm / 25.4 * 72, s.Height / 100 * page.HeightMm / 25.4 * 72));
        if (s.Missing is { } missing)
            sb.Append("<div class=\"missing\">").Append(Esc(missing)).Append("</div>");
        if (s.Text.Count > 0)
        {
            var (l, t, r, b) = s.Inset;
            sb.Append(CultureInfo.InvariantCulture, $"<div class=\"tx\" style=\"padding:{t:0.#}pt {r:0.#}pt {b:0.#}pt {l:0.#}pt;justify-content:{(s.Anchor == Anchor.Middle ? "center" : s.Anchor == Anchor.Bottom ? "flex-end" : "flex-start")}\">");
            foreach (var p in s.Text)
                Paragraph(p, sb);
            sb.Append("</div>");
        }
        sb.Append("</div>");
    }

    private static string Flip(SlideShape s) => s.FlipX || s.FlipY ? $";transform:scale({(s.FlipX ? -1 : 1)},{(s.FlipY ? -1 : 1)})" : "";

    private static void Outline(SlideShape s, StringBuilder sb)
    {
        if (s.Fill is null && s.LineColor is null)
            return;
        if (s.Kind is ShapeKind.Line or ShapeKind.Path)
        {
            var path = s.Kind == ShapeKind.Line ? "M0 0L100 100" : s.Path!;
            sb.Append("<svg viewBox=\"0 0 100 100\" preserveAspectRatio=\"none\" aria-hidden=\"true\"").Append(s.FlipX || s.FlipY ? $" style=\"{Flip(s)[1..]}\"" : "").Append("><path d=\"").Append(path).Append("\" fill=\"")
              .Append(s.Kind == ShapeKind.Line ? "none" : SvgFill(s.Fill)).Append('"');
            if (s.LineColor is not null)
                sb.Append(CultureInfo.InvariantCulture, $" stroke=\"{s.LineColor}\" stroke-width=\"{Math.Max(0.5, s.LinePt):0.##}pt\" vector-effect=\"non-scaling-stroke\"");
            sb.Append("/></svg>");
            return;
        }
        sb.Append("<div class=\"box").Append(s.Kind switch { ShapeKind.Ellipse => " round", ShapeKind.Rounded => " soft", _ => "" }).Append("\" style=\"");
        if (s.Fill is not null)
            sb.Append("background:").Append(Esc(s.Fill)).Append(';');
        if (s.LineColor is not null)
            sb.Append(CultureInfo.InvariantCulture, $"border:{Math.Max(0.5, s.LinePt):0.##}pt solid {s.LineColor}");
        sb.Append("\"></div>");
    }

    /// <summary>SVG has no CSS gradients; the first colour of one stands for it.</summary>
    private static string SvgFill(string? fill)
    {
        if (fill is null) return "none";
        var at = fill.IndexOf('#');
        return at > 0 && fill.Length >= at + 7 ? fill.Substring(at, 7) : fill;
    }

    private static void Table(SlideShape s, TableBlock table, StringBuilder sb)
    {
        sb.Append("<table><colgroup>");
        foreach (var c in s.ColumnShares)
            sb.Append(CultureInfo.InvariantCulture, $"<col style=\"width:{c:0.##}%\">");
        sb.Append("</colgroup>");
        foreach (var row in table.Rows)
        {
            sb.Append("<tr>");
            foreach (var cell in row)
            {
                sb.Append(cell.IsHeader ? "<th" : "<td");
                if (cell.ColumnSpan > 1) sb.Append(CultureInfo.InvariantCulture, $" colspan=\"{cell.ColumnSpan}\"");
                if (cell.RowSpan > 1) sb.Append(CultureInfo.InvariantCulture, $" rowspan=\"{cell.RowSpan}\"");
                if (cell.Fill is not null) sb.Append(" style=\"background:").Append(Esc(cell.Fill)).Append('"');
                sb.Append('>');
                foreach (var p in cell.Blocks.OfType<Paragraph>())
                {
                    sb.Append("<div").Append(HtmlRenderer.Place(p.Source)).Append(p.Style.Align is TextAlign.Center ? " style=\"text-align:center\"" : p.Style.Align is TextAlign.End ? " style=\"text-align:right\"" : "").Append('>');
                    Runs(p.Runs, sb);
                    sb.Append("</div>");
                }
                sb.Append(cell.IsHeader ? "</th>" : "</td>");
            }
            sb.Append("</tr>");
        }
        sb.Append("</table>");
    }

    private static void Paragraph(SlideParagraph p, StringBuilder sb)
    {
        var size = p.Runs.Count == 0 ? 18 : p.Runs.Max(r => r.Style.FontSizePt ?? 18);
        sb.Append(CultureInfo.InvariantCulture, $"<div class=\"p\"{HtmlRenderer.Place(p.Source)} style=\"font-size:{size:0.##}pt;line-height:{p.LineHeight * 1.2:0.###}");
        if (p.Align != TextAlign.Start)
            sb.Append(";text-align:").Append(p.Align switch { TextAlign.Center => "center", TextAlign.End => "right", _ => "justify" });
        if (p.IndentPt != 0) sb.Append(CultureInfo.InvariantCulture, $";padding-left:{Math.Max(0, p.IndentPt):0.#}pt");
        if (p.HangPt != 0) sb.Append(CultureInfo.InvariantCulture, $";text-indent:{p.HangPt:0.#}pt");
        if (p.SpaceBeforePt > 0) sb.Append(CultureInfo.InvariantCulture, $";margin-top:{p.SpaceBeforePt:0.#}pt");
        if (p.SpaceAfterPt > 0) sb.Append(CultureInfo.InvariantCulture, $";margin-bottom:{p.SpaceAfterPt:0.#}pt");
        sb.Append("\">");
        if (p.Bullet is not null)
        {
            var colour = p.BulletColor ?? p.Runs.Select(r => r.Style.Color).FirstOrDefault(c => c is not null);
            sb.Append(CultureInfo.InvariantCulture, $"<span class=\"bu no-index\" style=\"min-width:{Math.Max(size * 0.6, -p.HangPt):0.#}pt{(colour is null ? "" : ";color:" + colour)}\">").Append(Esc(p.Bullet)).Append("</span>");
        }
        if (p.Text.Length == 0)
            sb.Append("&#8203;");
        Runs(p.Runs, sb);
        sb.Append("</div>");
    }

    private static void Runs(IEnumerable<Run> runs, StringBuilder sb)
    {
        foreach (var r in runs)
        {
            if (r.Text.Length == 0)
                continue;
            var s = r.Style;
            var css = new StringBuilder();
            if (s.FontSizePt is { } pt) css.Append(CultureInfo.InvariantCulture, $"font-size:{(s.Superscript || s.Subscript ? pt * 0.66 : pt):0.##}pt;");
            if (s.Color is { } colour) css.Append("color:").Append(colour).Append(';');
            if (s.Bold) css.Append("font-weight:700;");
            if (s.Italic) css.Append("font-style:italic;");
            if (s.Underline || s.Strike) css.Append("text-decoration:").Append(s.Underline ? "underline " : "").Append(s.Strike ? "line-through" : "").Append(';');
            if (s.Superscript) css.Append("vertical-align:super;");
            if (s.Subscript) css.Append("vertical-align:sub;");
            css.Append(Font(s.FontFamily, r.Text));
            if (r.Link is not null) sb.Append("<a href=\"").Append(Esc(r.Link)).Append("\">");
            sb.Append("<span style=\"").Append(css).Append("\">").Append(Esc(r.Text).Replace("\n", "<br>")).Append("</span>");
            if (r.Link is not null) sb.Append("</a>");
        }
    }

    /// <summary>
    /// The nearest font there is on a phone. The common Office fonts are narrower than the phone's own sans serif, so
    /// the letters are set closer to keep lines breaking where they did.
    /// </summary>
    private static string Font(string? name, string text)
    {
        if (name is null)
            return "";
        var n = name.ToLowerInvariant();
        if (n.Contains("times") || n.Contains("georgia") || n.Contains("cambria") || n.Contains("garamond") || n.Contains("serif") && !n.Contains("sans"))
            return "font-family:Tinos,serif;";
        if (n.Contains("courier") || n.Contains("consolas") || n.Contains("mono"))
            return "font-family:'JetBrains Mono',monospace;";
        return n.Contains("calibri") || n.Contains("aptos") || n.Contains("gill") || n.Contains("tw cen") || n.Contains("corbel")
            // Letters that join, as in Hindi, must not be moved.
            ? text.All(ch => ch < 0x0250 || ch >= 0x2000 && ch < 0x2100) ? "letter-spacing:-.035em;" : "" : "";
    }

    private static void Image(StringBuilder sb, byte[] data, string mime, string alt, string css) =>
        sb.Append("<img alt=\"").Append(Esc(alt)).Append("\" src=\"data:").Append(mime).Append(";base64,").Append(Convert.ToBase64String(data)).Append("\" style=\"").Append(css).Append("\">");

    private static string Esc(string s) => WebUtility.HtmlEncode(s);
}
