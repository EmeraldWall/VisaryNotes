using System.Globalization;
using System.Net;
using System.Text;
using VisaryNotes.Core.Documents;
using VisaryNotes.Core.Theming;
using static VisaryNotes.Core.Localization.L;

namespace VisaryNotes.Core.Rendering;

public enum ViewMode
{
    Reading,
    Original
}

/// <summary>
/// A highlighted passage and where it is: the words around it and, in a document with pages, the page. The passage
/// is found again by these, so the right one is marked when the same words appear more than once.
/// </summary>
public sealed record HighlightMark(int Id, string Text, string Before = "", string After = "", int Page = 0);

/// <param name="TopInsetPx">Space the app's top bar covers, reserved from the first frame so text never starts under it.</param>
/// <param name="BottomInsetPx">Space the app's bottom bars cover.</param>
/// <param name="TaskBoxes">Task boxes can be ticked, which the page reports as a "task" message (a note's view).</param>
public sealed record ReaderSettings(Theme Theme, double FontSizePx = 17, string ReadingFont = "Literata",
    double TopInsetPx = 0, double BottomInsetPx = 0, bool TaskBoxes = false);

/// <summary>
/// Turns the document model into a self contained HTML page for the in app WebView.
/// The page talks back to the app through visary:// navigations, which the app intercepts and cancels.
/// </summary>
public static class HtmlRenderer
{
    /// <summary>Fonts bundled with the app, and the metric compatible or closest substitute for common document fonts.</summary>
    private static readonly Dictionary<string, (string Css, string? Note)> FontMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Times New Roman"] = ("'Tinos', 'Times New Roman', serif", "Times New Roman shown as Tinos, same metrics"),
        ["Times"] = ("'Tinos', serif", null),
        ["Liberation Serif"] = ("'Tinos', serif", null),
        ["Tinos"] = ("'Tinos', serif", null),
        ["Georgia"] = ("Georgia, 'Literata', serif", null),
        ["Cambria"] = ("'Literata', serif", "Cambria shown as Literata"),
        ["Calibri"] = ("sans-serif", "Calibri shown as the system sans serif"),
        ["Arial"] = ("Arial, sans-serif", null),
        ["Helvetica"] = ("Helvetica, Arial, sans-serif", null),
        ["Liberation Sans"] = ("sans-serif", null),
        ["Courier New"] = ("'Courier New', 'JetBrains Mono', monospace", null),
        ["Consolas"] = ("'JetBrains Mono', monospace", "Consolas shown as JetBrains Mono"),
        ["Liberation Mono"] = ("'JetBrains Mono', monospace", null)
    };

    public static string Render(Document doc, ViewMode mode, ReaderSettings settings, IReadOnlyCollection<HighlightMark>? highlights = null)
    {
        var body = new StringBuilder();
        var notes = new SortedSet<string>(doc.Warnings);

        if (mode == ViewMode.Reading)
        {
            body.Append("<main class=\"reading\">");
            if (!string.IsNullOrWhiteSpace(doc.Title) && doc.Format != DocumentFormat.PlainText && doc.Blocks.FirstOrDefault() is not Heading)
                body.Append("<h1 class=\"doc-title\">").Append(Esc(doc.Title)).Append("</h1>");
            foreach (var b in doc.Blocks)
                RenderBlock(b, body, mode, notes, 0);
            body.Append("</main>");
        }
        else if (doc.Format == DocumentFormat.PlainText)
        {
            // A text file has no page. Its original form is its own characters and line breaks in a fixed
            // width font, wrapped at the screen edge rather than shrunk onto a paper page.
            foreach (var block in doc.Blocks)
                RenderBlock(block, body, mode, notes, 0);
        }
        else
        {
            RenderPages(doc, body, notes);
        }

        return Page(body.ToString(), mode, settings, doc.Page, highlights, notes);
    }

    /// <summary>Wraps already rendered HTML (for example Markdown from Markdig) in the themed reader page.</summary>
    public static string Page(string bodyHtml, ViewMode mode, ReaderSettings settings, PageSetup? page = null,
        IReadOnlyCollection<HighlightMark>? highlights = null, IEnumerable<string>? notes = null, string? paged = null, string? paper = null)
    {
        var t = settings.Theme;
        var css = new StringBuilder();
        css.Append(":root{");
        foreach (var (k, v) in t.Colors)
            css.Append("--").Append(k).Append(':').Append(v).Append(';');
        // Thin lines: ink at a low strength.
        var hair = Contrast.Parse(t.Ink).Select(v => Num(Math.Round(v * 255)));
        css.Append("--hair:rgba(").AppendJoin(',', hair).Append(',').Append(Num(t.HairAlpha)).Append(");");
        css.Append("--scheme:").Append(t.IsDark ? "dark" : "light").Append(';');
        css.Append("--read-size:").Append(Num(settings.FontSizePx)).Append("px;");
        css.Append("--read-font:'").Append(settings.ReadingFont).Append("',Georgia,serif;");
        css.Append("--vn-top:").Append(Num(settings.TopInsetPx)).Append("px;--vn-bottom:").Append(Num(settings.BottomInsetPx)).Append("px}");
        css.Append(BaseCss);
        // The highlight layer does not see the page's colour variables in every WebView, so its colours are written out.
        css.Append("::highlight(vn-hl){background-color:").Append(t.Highlight).Append(";text-decoration:underline 2px ").Append(t.Accent).Append('}');
        css.Append("::highlight(vn-find){background-color:").Append(t.Highlight).Append('}');
        css.Append("::highlight(vn-find-now){background-color:").Append(t.Accent).Append(";color:").Append(t.OnAccent).Append('}');

        var sb = new StringBuilder();
        sb.Append("<!doctype html><html").Append(paper is not null ? " class=\"print\"" : bodyHtml.StartsWith("<div class=\"desk\"", StringComparison.Ordinal) ? " class=\"on-desk\"" : "").Append("><head><meta charset=\"utf-8\">");
        // Pinch zoom is allowed in both views (the WebView turns it on in WebFiles), never below 100 percent.
        sb.Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1, minimum-scale=1, maximum-scale=5, user-scalable=yes\">");
        sb.Append("<style>").Append(css).Append(paper).Append("</style></head><body class=\"").Append(mode == ViewMode.Reading ? "mode-reading" : "mode-original").Append("\">");
        sb.Append(bodyHtml);
        var noteList = notes?.ToList() ?? [];
        if (noteList.Count > 0)
        {
            sb.Append("<p class=\"notice no-index\">");
            sb.Append(Esc(string.Join(". ", noteList)));
            sb.Append("</p>");
        }
        // A page on its way to the printer needs no script.
        if (paper is not null)
            return sb.Append("</body></html>").ToString();
        sb.Append("<script>window.vnConfig=").Append(System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["highlights"] = Marks(highlights ?? []),
            ["taskBoxes"] = settings.TaskBoxes,
            ["paged"] = paged,
            ["words"] = new Dictionary<string, string> { ["size"] = T("Change size"), ["ink"] = T("Change colour"), ["off"] = T("Remove") }
        })).Append(';').Append(BridgeJs).Append("</script>");
        sb.Append("</body></html>");
        return sb.ToString();
    }

    /// <summary>
    /// The frame of a PDF: every page at its size, empty. The page asks for what it needs as the reader moves
    /// (reader.js, "pages") and the app answers with the drawn page and its words, or its reflowed text.
    /// </summary>
    public static string RenderPdf(PdfSession pdf, ViewMode mode, ReaderSettings settings, IReadOnlyCollection<HighlightMark>? highlights = null)
    {
        var body = new StringBuilder();
        if (mode == ViewMode.Reading)
        {
            body.Append("<main class=\"reading\">");
            for (var i = 1; i <= pdf.Pages.Count; i++)
                body.Append(CultureInfo.InvariantCulture, $"<section class=\"flow-page\" data-page=\"{i}\"><div class=\"flow-mark no-index\" aria-hidden=\"true\">{i}</div><div class=\"flow-body\"></div></section>");
            body.Append("</main>");
        }
        else
        {
            body.Append("<div class=\"desk\" data-page-width-mm=\"").Append(Num(pdf.Pages.Count == 0 ? PageSetup.A4.WidthMm : pdf.Pages.Max(p => p.WidthMm))).Append("\">");
            for (var i = 1; i <= pdf.Pages.Count; i++)
            {
                var p = pdf.Pages[i - 1];
                body.Append(CultureInfo.InvariantCulture,
                    $"<section class=\"page pdf-page\" data-page=\"{i}\" data-w=\"{p.WidthMm:0.##}\" data-h=\"{p.HeightMm:0.##}\" style=\"width:{p.WidthMm:0.##}mm;height:{p.HeightMm:0.##}mm\">");
                body.Append(CultureInfo.InvariantCulture, $"<img alt=\"\"><span class=\"pdf-wait no-index\">{i}</span><div class=\"pdf-text\"></div></section>");
            }
            body.Append("</div>");
        }
        return Page(body.ToString(), mode, settings, null, highlights, null, mode == ViewMode.Reading ? "flow" : "original");
    }

    /// <summary>The frame of a presentation, filled in slide by slide like a PDF.</summary>
    public static string RenderSlides(Document doc, ViewMode mode, ReaderSettings settings, IReadOnlyCollection<HighlightMark>? highlights = null)
    {
        var body = new StringBuilder();
        var reading = mode == ViewMode.Reading;
        body.Append(reading ? "<main class=\"reading\">" : $"<div class=\"desk\" data-page-width-mm=\"{Num(doc.Page.WidthMm)}\">");
        foreach (var s in doc.Slides)
            if (reading)
                body.Append(CultureInfo.InvariantCulture, $"<section class=\"flow-page\" data-page=\"{s.Number}\"><div class=\"flow-mark no-index\" aria-hidden=\"true\">{s.Number}</div><div class=\"flow-body\"></div></section>");
            else
                body.Append(CultureInfo.InvariantCulture, $"<section class=\"page slide\" data-page=\"{s.Number}\" style=\"width:{doc.Page.WidthMm:0.##}mm;height:{doc.Page.HeightMm:0.##}mm\"><div class=\"flow-body\"></div></section>");
        body.Append(reading ? "</main>" : "</div>");
        return Page(body.ToString(), mode, settings, null, highlights, doc.Warnings, reading ? "flow" : "original");
    }

    /// <summary>The frame of a workbook, filled in with rows as the reader moves.</summary>
    public static string RenderSheets(Document doc, ViewMode mode, ReaderSettings settings, IReadOnlyCollection<HighlightMark>? highlights = null) =>
        Page(SheetRenderer.Frame(doc, mode), mode, settings, null, highlights, doc.Warnings, "sheet");

    /// <summary>
    /// The whole document as a page for the printer: with its own paper size and margins, slides one to a sheet, and
    /// wide tables turned sideways and made to fit. A PDF is not printed from here, as the file itself is its print.
    /// </summary>
    public static (string Html, bool Sideways) ForPrint(LoadedDocument opened, Theme light)
    {
        var settings = new ReaderSettings(light, 15);
        string Paper(double w, double h, string margin) => string.Create(CultureInfo.InvariantCulture, $"@page{{size:{w:0.##}mm {h:0.##}mm;margin:{margin}}}");
        if (opened.Model is not { } doc)
            return (Page(MarkdownRenderer.ToHtml(opened.Markdown ?? ""), ViewMode.Reading, settings, paper: Paper(210, 297, "18mm")), false);
        if (opened.IsSheet)
        {
            var width = SheetRenderer.PrintWidth(doc);
            // Millimetres an A4 page has for a table, standing and lying, in the 96 to an inch of the page.
            var sideways = width > 186 * 96 / 25.4;
            var zoom = Math.Clamp((sideways ? 273 : 186) * 96 / 25.4 / Math.Max(1, width), 0.4, 1);
            return (Page(SheetRenderer.Whole(doc, zoom), ViewMode.Original, settings, paper: sideways ? Paper(297, 210, "12mm") : Paper(210, 297, "12mm")), sideways);
        }
        if (opened.IsSlides)
        {
            var body = new StringBuilder("<div class=\"desk\">");
            foreach (var s in doc.Slides)
                body.Append(CultureInfo.InvariantCulture, $"<section class=\"page slide\" style=\"width:{doc.Page.WidthMm:0.##}mm;height:{doc.Page.HeightMm:0.##}mm\"><div class=\"flow-body\">")
                    .Append(opened.PageHtml(s.Number, ViewMode.Original)).Append("</div></section>");
            return (Page(body.Append("</div>").ToString(), ViewMode.Original, settings, paper: Paper(doc.Page.WidthMm, doc.Page.HeightMm, "0")), doc.Page.WidthMm > doc.Page.HeightMm);
        }
        var p = doc.Page;
        var plain = doc.Format == DocumentFormat.PlainText;
        var text = new StringBuilder();
        if (plain)
            foreach (var b in doc.Blocks)
                RenderBlock(b, text, ViewMode.Original, [], 0);
        else
            RenderPages(doc, text, []);
        var margins = string.Create(CultureInfo.InvariantCulture, $"{p.MarginTopMm:0.##}mm {p.MarginRightMm:0.##}mm {p.MarginBottomMm:0.##}mm {p.MarginLeftMm:0.##}mm");
        // The margins belong to the sheet of paper now, so that the second and later sheets have them too.
        return (Page(text.ToString(), ViewMode.Original, settings, paper: Paper(p.WidthMm, p.HeightMm, margins) + ".page{width:auto!important;min-height:0!important;padding:0!important}.original-text{padding:0;font-size:10pt}"), p.WidthMm > p.HeightMm);
    }

    /// <summary>The reflowed text of some blocks alone, to fill one page of <see cref="RenderPdf"/>.</summary>
    public static string Fragment(IEnumerable<Block> blocks)
    {
        var sb = new StringBuilder();
        var notes = new SortedSet<string>();
        foreach (var b in blocks)
            RenderBlock(b, sb, ViewMode.Reading, notes, 0);
        return sb.ToString();
    }

    /// <summary>The words of a page as reader.js takes them: text, box in fractions of the page, end of line.</summary>
    public static string WordsJson(IEnumerable<PdfWord> words)
    {
        static double R(double v) => double.IsFinite(v) ? Math.Round(v, 5) : 0;
        return System.Text.Json.JsonSerializer.Serialize(words.Select(w => new object[] { w.Text, R(w.X), R(w.Y), R(w.Width), R(w.Height), w.EndsLine ? 1 : 0 }));
    }

    private static void RenderPages(Document doc, StringBuilder body, SortedSet<string> notes)
    {
        var p = doc.Page;
        var pageStyle = string.Create(CultureInfo.InvariantCulture,
            $"width:{p.WidthMm:0.##}mm;min-height:{p.HeightMm:0.##}mm;padding:{p.MarginTopMm:0.##}mm {p.MarginRightMm:0.##}mm {p.MarginBottomMm:0.##}mm {p.MarginLeftMm:0.##}mm;");
        var columns = p.Columns > 1 ? $" style=\"column-count:{p.Columns};column-gap:8mm\"" : "";

        body.Append("<div class=\"desk\" data-page-width-mm=\"").Append(Num(p.WidthMm)).Append("\">");
        var pageNumber = 1;
        void Open()
        {
            body.Append("<section class=\"page\" style=\"").Append(pageStyle).Append("\">");
            if (doc.HeaderText is not null)
                body.Append("<header class=\"page-header\">").Append(Esc(doc.HeaderText)).Append("</header>");
            body.Append("<div class=\"page-body\"").Append(columns).Append('>');
        }
        void Close()
        {
            body.Append("</div>");
            body.Append("<footer class=\"page-footer\">").Append(Esc(doc.FooterText ?? $"Page {pageNumber}")).Append("</footer>");
            body.Append("</section>");
            pageNumber++;
        }

        Open();
        foreach (var b in doc.Blocks)
        {
            if (b is PageBreak)
            {
                Close();
                Open();
                continue;
            }
            RenderBlock(b, body, ViewMode.Original, notes, 0);
        }
        Close();
        body.Append("</div>");
    }

    private static void RenderBlock(Block block, StringBuilder sb, ViewMode mode, SortedSet<string> notes, int depth)
    {
        if (depth > ReadLimits.MaxNestingDepth)
            return;
        var original = mode == ViewMode.Original;

        switch (block)
        {
            case Heading h:
                sb.Append("<h").Append(h.Level).Append(Place(h.Source)).Append(original ? ParaAttr(h.Style) : "").Append('>');
                RenderRuns(h.Runs, sb, original, notes);
                sb.Append("</h").Append(h.Level).Append('>');
                break;
            case Paragraph p:
                if (p.IsEmpty)
                {
                    if (original)
                        sb.Append("<p class=\"empty\"").Append(Place(p.Source)).Append(">&#8203;</p>");
                    break;
                }
                sb.Append("<p").Append(Place(p.Source)).Append(original ? ParaAttr(p.Style) : "").Append('>');
                RenderRuns(p.Runs, sb, original, notes);
                sb.Append("</p>");
                break;
            case ListBlock l:
                sb.Append(l.Ordered ? "<ol>" : "<ul>");
                foreach (var item in l.Items)
                {
                    sb.Append("<li>");
                    foreach (var b in item)
                        RenderBlock(b, sb, mode, notes, depth + 1);
                    sb.Append("</li>");
                }
                sb.Append(l.Ordered ? "</ol>" : "</ul>");
                break;
            case TableBlock t:
                if (!original && t.Rows.Count > 0 && t.Rows.Max(r => r.Count) == 2)
                {
                    // Two column tables read best on a phone as label and value pairs.
                    sb.Append("<dl class=\"pairs\">");
                    foreach (var row in t.Rows)
                    {
                        sb.Append("<div><dt>");
                        foreach (var b in row[0].Blocks) RenderBlock(b, sb, mode, notes, depth + 1);
                        sb.Append("</dt><dd>");
                        if (row.Count > 1)
                            foreach (var b in row[1].Blocks) RenderBlock(b, sb, mode, notes, depth + 1);
                        sb.Append("</dd></div>");
                    }
                    sb.Append("</dl>");
                    break;
                }
                sb.Append("<div class=\"table-wrap\"><table>");
                foreach (var row in t.Rows)
                {
                    sb.Append("<tr>");
                    foreach (var c in row)
                    {
                        var tag = c.IsHeader ? "th" : "td";
                        sb.Append('<').Append(tag);
                        if (c.ColumnSpan > 1) sb.Append(" colspan=\"").Append(c.ColumnSpan).Append('"');
                        if (c.RowSpan > 1) sb.Append(" rowspan=\"").Append(c.RowSpan).Append('"');
                        sb.Append('>');
                        foreach (var b in c.Blocks) RenderBlock(b, sb, mode, notes, depth + 1);
                        sb.Append("</").Append(tag).Append('>');
                    }
                    sb.Append("</tr>");
                }
                sb.Append("</table></div>");
                break;
            case ImageBlock img:
                sb.Append("<figure><img alt=\"").Append(Esc(img.Alt ?? "")).Append("\" src=\"data:").Append(img.MimeType)
                  .Append(";base64,").Append(Convert.ToBase64String(img.Data)).Append('"');
                if (original && img.WidthMm is { } w)
                    sb.Append(" style=\"width:").Append(Num(w)).Append("mm\"");
                sb.Append("></figure>");
                break;
            case Preformatted pre when original:
                sb.Append(PlainTextLayout.Original(pre.Text));
                break;
            case Preformatted pre:
                sb.Append(PlainTextLayout.Reading(pre.Text));
                break;
            case Quote q:
                sb.Append("<blockquote>");
                foreach (var b in q.Blocks) RenderBlock(b, sb, mode, notes, depth + 1);
                sb.Append("</blockquote>");
                break;
            case HorizontalRule:
                sb.Append("<hr>");
                break;
        }
    }

    /// <summary>Lets the page say which paragraph of the file was tapped while it is being changed.</summary>
    private static string Place(int? source) => source is { } place ? string.Create(CultureInfo.InvariantCulture, $" data-p=\"{place}\"") : "";

    /// <summary>One paragraph alone as the page shows it, to put in the place of the old one. Null when it is not shown, or not by itself.</summary>
    public static string? Paragraph(Document doc, int source, ViewMode mode)
    {
        static Block? Find(IEnumerable<Block> blocks, int source)
        {
            foreach (var b in blocks)
            {
                var found = b switch
                {
                    Heading h => h.Source == source ? h : null,
                    Paragraph p => p.Source == source ? p : null,
                    ListBlock l => l.Items.Select(i => Find(i, source)).FirstOrDefault(x => x is not null),
                    TableBlock t => t.Rows.SelectMany(r => r).Select(c => Find(c.Blocks, source)).FirstOrDefault(x => x is not null),
                    _ => (Block?)null
                };
                if (found is not null)
                    return found;
            }
            return null;
        }
        if (Find(doc.Blocks, source) is not { } block)
            return null;
        var sb = new StringBuilder();
        RenderBlock(block, sb, mode, [], 0);
        return sb.Length == 0 ? null : sb.ToString();
    }

    private static string ParaAttr(ParagraphStyle s)
    {
        if (s == ParagraphStyle.Default)
            return "";
        var css = new StringBuilder();
        if (s.Align != TextAlign.Start)
            css.Append("text-align:").Append(s.Align switch { TextAlign.Center => "center", TextAlign.End => "right", _ => "justify" }).Append(';');
        if (s.IndentLeftMm != 0) css.Append("margin-left:").Append(Num(s.IndentLeftMm)).Append("mm;");
        if (s.IndentFirstLineMm != 0) css.Append("text-indent:").Append(Num(s.IndentFirstLineMm)).Append("mm;");
        if (s.SpaceBeforePt != 0) css.Append("margin-top:").Append(Num(s.SpaceBeforePt)).Append("pt;");
        if (s.SpaceAfterPt != 0) css.Append("margin-bottom:").Append(Num(s.SpaceAfterPt)).Append("pt;");
        return css.Length == 0 ? "" : $" style=\"{css}\"";
    }

    private static void RenderRuns(IEnumerable<Run> runs, StringBuilder sb, bool original, SortedSet<string> notes)
    {
        foreach (var r in runs)
        {
            var s = r.Style;
            var css = new StringBuilder();
            if (original)
            {
                if (s.FontFamily is { } f)
                {
                    if (FontMap.TryGetValue(f, out var mapped))
                    {
                        css.Append("font-family:").Append(mapped.Css).Append(';');
                        if (mapped.Note is not null)
                            notes.Add(mapped.Note);
                    }
                    else
                    {
                        css.Append("font-family:'").Append(f.Replace("'", "")).Append("',serif;");
                    }
                }
                if (s.FontSizePt is { } pt) css.Append("font-size:").Append(Num(pt)).Append("pt;");
                if (s.Color is { } c && IsHex(c)) css.Append("color:").Append(c).Append(';');
                if (s.Highlight is { } bg && IsHex(bg)) css.Append("background:").Append(bg).Append(';');
            }

            var open = new StringBuilder();
            var close = new StringBuilder();
            void Wrap(string tag)
            {
                open.Append('<').Append(tag).Append('>');
                close.Insert(0, $"</{tag}>");
            }
            if (s.Bold) Wrap("strong");
            if (s.Italic) Wrap("em");
            if (s.Underline) Wrap("u");
            if (s.Strike) Wrap("s");
            if (s.Superscript) Wrap("sup");
            if (s.Subscript) Wrap("sub");
            if (s.Monospace) Wrap("code");

            if (r.Link is not null)
                sb.Append("<a href=\"").Append(Esc(r.Link)).Append("\">");
            if (css.Length > 0)
                sb.Append("<span style=\"").Append(css).Append("\">");
            sb.Append(open).Append(Esc(r.Text).Replace("\n", "<br>")).Append(close);
            if (css.Length > 0)
                sb.Append("</span>");
            if (r.Link is not null)
                sb.Append("</a>");
        }
    }

    private static bool IsHex(string s) => s.Length == 7 && s[0] == '#' && s.Skip(1).All(Uri.IsHexDigit);

    public static string Esc(string s) => WebUtility.HtmlEncode(s);

    private static string Num(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);

    private static IEnumerable<object> Marks(IEnumerable<HighlightMark> marks) =>
        marks.Select(m => new { i = m.Id, t = m.Text, b = m.Before, a = m.After, p = m.Page });

    /// <summary>The highlights as the page's script takes them, for window.vnSetHighlights.</summary>
    public static string MarksJson(IEnumerable<HighlightMark> marks) => System.Text.Json.JsonSerializer.Serialize(Marks(marks));

    // The page's styles and script are plain files (Rendering/Assets), so they can be read and tested as such.
    private static readonly string BaseCss = Asset("reader.css");
    private static readonly string BridgeJs = Asset("reader.js");

    private static string Asset(string name)
    {
        using var stream = typeof(HtmlRenderer).Assembly.GetManifestResourceStream("VisaryNotes." + name)
            ?? throw new InvalidOperationException($"{name} is missing from the assembly.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
