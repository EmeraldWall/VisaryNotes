using System.Globalization;
using System.Net;
using System.Text;
using VisaryNotes.Core.Documents;
using static VisaryNotes.Core.Localization.L;

namespace VisaryNotes.Core.Rendering;

/// <summary>
/// Shows a workbook on a phone in two ways: as a table whose headings and first column stay in sight, and as cards,
/// where every row becomes a short list of heading and value that needs no sideways scrolling. The page holds only
/// the rows near the reader and asks for more (reader.js, "rows").
/// </summary>
public static class SheetRenderer
{
    /// <summary>Rows sent at a time.</summary>
    public const int Chunk = 80;

    public static string Frame(Document doc, ViewMode mode)
    {
        var sb = new StringBuilder("<div class=\"book ").Append(mode == ViewMode.Reading ? "cards" : "grid").Append("\">");
        if (doc.Sheets.Count > 1)
        {
            sb.Append("<nav class=\"tabs no-index\">");
            for (var i = 0; i < doc.Sheets.Count; i++)
                sb.Append(CultureInfo.InvariantCulture, $"<button data-tab=\"{i + 1}\">").Append(Esc(doc.Sheets[i].Name)).Append("</button>");
            sb.Append("</nav>");
        }
        for (var i = 0; i < doc.Sheets.Count; i++)
        {
            var sheet = doc.Sheets[i];
            sb.Append(CultureInfo.InvariantCulture, $"<section class=\"sheet\" data-page=\"{i + 1}\" data-first=\"{FirstRow(sheet)}\" data-rows=\"{sheet.Rows.Count}\" hidden>");
            if (sheet.Rows.Count == 0)
                sb.Append("<p class=\"notice no-index\">").Append(Esc(T("This sheet is empty."))).Append("</p>");
            else if (mode == ViewMode.Reading)
                sb.Append("<div class=\"rows\"></div>");
            else
                Table(sheet, sb);
            if (sheet.Cut)
                sb.Append("<p class=\"notice no-index\">").Append(Esc(T("This sheet is very large. Only its first part is shown."))).Append("</p>");
            sb.Append("</section>");
        }
        return sb.Append("</div>").ToString();
    }

    /// <summary>Rows of one sheet that are printed. More would take the phone minutes and a printer hundreds of pages.</summary>
    private const int MostPrinted = 3000;

    /// <summary>Every sheet with all its rows, for the printer.</summary>
    /// <param name="zoom">Makes wide tables fit the paper.</param>
    internal static string Whole(Document doc, double zoom)
    {
        var sb = new StringBuilder("<div class=\"book grid\" style=\"width:auto;font-size:15px\">");
        foreach (var sheet in doc.Sheets.Where(s => s.Rows.Count > 0))
        {
            sb.Append("<section class=\"sheet\">");
            if (doc.Sheets.Count > 1)
                sb.Append("<h2>").Append(Esc(sheet.Name)).Append("</h2>");
            sb.Append(CultureInfo.InvariantCulture, $"<div style=\"zoom:{zoom:0.###}\">");
            Table(sheet, sb, Rows(sheet, FirstRow(sheet), Math.Min(sheet.Rows.Count, MostPrinted), ViewMode.Original));
            sb.Append("</div>");
            if (sheet.Rows.Count > MostPrinted)
                sb.Append("<p class=\"notice cut\">").Append(Esc(T("Only the first {0} rows are printed.", MostPrinted))).Append("</p>");
            sb.Append("</section>");
        }
        return sb.Append("</div>").ToString();
    }

    /// <summary>The widest table of a workbook in pixels.</summary>
    internal static double PrintWidth(Document doc) => doc.Sheets.Where(s => s.Rows.Count > 0).Select(s => s.Columns.Sum(c => Width(s, c))).DefaultIfEmpty(0).Max();

    /// <summary>The first row below the headings. Rows above a heading, such as a title, are kept above the table.</summary>
    private static int FirstRow(Sheet sheet) => sheet.Header + 1;

    private static void Table(Sheet sheet, StringBuilder sb, string rows = "")
    {
        var columns = sheet.Columns;
        var widths = columns.Select(c => Width(sheet, c)).ToList();
        // Lines above the headings, such as the name of the sheet, are text. In the table they would only make columns wide.
        for (var r = 0; r < sheet.Header; r++)
            if (sheet.Rows[r].Cells.Values.Select(c => c.Text).Where(t => t.Length > 0).ToList() is { Count: > 0 } line)
                sb.Append(CultureInfo.InvariantCulture, $"<p class=\"above\" data-row=\"{r}\">").Append(Esc(string.Join("   ", line)).Replace("\n", "<br>")).Append("</p>");
        sb.Append(CultureInfo.InvariantCulture, $"<table style=\"width:{widths.Sum() / TextSize:0.##}em\"><colgroup>");
        foreach (var w in widths)
            sb.Append(CultureInfo.InvariantCulture, $"<col style=\"width:{w / TextSize:0.##}em\">");
        sb.Append("</colgroup>");
        if (sheet.Header >= 0)
        {
            sb.Append("<thead>");
            Row(sheet, sheet.Header, columns, sb, "th");
            sb.Append("</thead>");
        }
        sb.Append("<tbody class=\"rows\">").Append(rows).Append("</tbody></table>");
    }

    /// <summary>Widths are measured for the usual text size (17 x 0.88) and written in em, so columns grow with the text.</summary>
    private const double TextSize = 15;

    /// <summary>A width that fits a phone: wide columns wrap instead of filling the screen by themselves.</summary>
    private static double Width(Sheet sheet, int column)
    {
        double longest = 0, unbroken = 0;
        foreach (var row in sheet.Rows.Skip(Math.Max(0, sheet.Header)).Take(200))
            if (row.Cells.TryGetValue(column, out var cell) && cell.ColumnSpan == 1)
            {
                var letter = cell.Bold || sheet.Header >= 0 && row == sheet.Rows[sheet.Header] ? 9.2 : 8.4;
                longest = Math.Max(longest, cell.Text.Split('\n').Max(l => l.Length) * letter);
                // Neither a number nor a word is broken in the middle, unless it is longer than half a phone.
                unbroken = Math.Max(unbroken, cell.IsNumber ? cell.Text.Length * 8.6 : cell.Text.Split((char[]?)null).Max(w => w.Length) * (letter + 0.9));
            }
        return Math.Clamp(Math.Max(Math.Min(longest, 190), Math.Min(unbroken, 230)) + 25, 48, 255);
    }

    /// <summary>Rows from one place to another, for the page to add.</summary>
    public static string Rows(Sheet sheet, int from, int to, ViewMode mode)
    {
        var sb = new StringBuilder();
        var columns = sheet.Columns;
        for (var r = Math.Max(0, from); r < Math.Min(to, sheet.Rows.Count); r++)
        {
            if (r == sheet.Header)
                continue;
            if (mode == ViewMode.Reading)
                Card(sheet, r, columns, sb);
            else
                Row(sheet, r, columns, sb, "td");
        }
        return sb.ToString();
    }

    private static void Row(Sheet sheet, int r, IReadOnlyList<int> columns, StringBuilder sb, string tag)
    {
        var row = sheet.Rows[r];
        sb.Append(CultureInfo.InvariantCulture, $"<tr data-row=\"{r}\">");
        var skip = 0;
        foreach (var c in columns)
        {
            if (skip > 0)
            {
                skip--;
                continue;
            }
            if (Covered(sheet, r, c))
                continue;
            if (!row.Cells.TryGetValue(c, out var cell))
            {
                sb.Append('<').Append(tag);
                Place(sheet, c, sb);
                sb.Append("></").Append(tag).Append('>');
                continue;
            }
            var span = cell.ColumnSpan == 1 ? 1 : columns.Count(x => x >= c && x < c + cell.ColumnSpan);
            skip = span - 1;
            sb.Append('<').Append(tag);
            Place(sheet, c, sb);
            var kind = (cell.IsNumber ? "n" : "") + (cell.Bold ? " b" : "");
            if (kind.Length > 0) sb.Append(" class=\"").Append(kind.Trim()).Append('"');
            if (span > 1) sb.Append(CultureInfo.InvariantCulture, $" colspan=\"{span}\"");
            if (cell.RowSpan > 1) sb.Append(CultureInfo.InvariantCulture, $" rowspan=\"{cell.RowSpan}\"");
            Colours(cell, sb);
            sb.Append('>').Append(Esc(cell.Text).Replace("\n", "<br>")).Append("</").Append(tag).Append('>');
        }
        sb.Append("</tr>");
    }

    private static void Place(Sheet sheet, int column, StringBuilder sb)
    {
        if (sheet.Typing)
            sb.Append(CultureInfo.InvariantCulture, $" data-c=\"{column}\"");
    }

    /// <summary>True for a place under a cell that was merged downwards from a row above.</summary>
    private static bool Covered(Sheet sheet, int r, int column)
    {
        foreach (var m in sheet.Tall)
            if (r > m.From && r <= m.To && column >= m.Left && column <= m.Right)
                return true;
        return false;
    }

    private static void Colours(SheetCell cell, StringBuilder sb)
    {
        if (cell.Fill is { } fill)
        {
            // The file's own fill keeps its meaning; the text on it is whichever of black and white can be read.
            var ink = cell.Color is { } own && ThemeColours.IsLight(own) != ThemeColours.IsLight(fill) ? own : ThemeColours.IsLight(fill) ? "15181A" : "FFFFFF";
            sb.Append(" style=\"background:#").Append(fill).Append(";color:#").Append(ink).Append('"');
        }
    }

    private static void Card(Sheet sheet, int r, IReadOnlyList<int> columns, StringBuilder sb)
    {
        var row = sheet.Rows[r];
        var filled = columns.Where(c => row.Cells.TryGetValue(c, out var cell) && cell.Text.Length > 0).ToList();
        if (filled.Count == 0)
            return;
        sb.Append(CultureInfo.InvariantCulture, $"<section class=\"card\" data-row=\"{r}\">");
        if (filled.Count == 1)
        {
            // A line by itself is a title or a remark, not a record.
            sb.Append("<p>").Append(Esc(row.Cells[filled[0]].Text).Replace("\n", "<br>")).Append("</p></section>");
            return;
        }
        // The first words name the record. A running number in front does not.
        var name = filled.FirstOrDefault(c => !row.Cells[c].IsNumber, filled[0]);
        sb.Append("<h3>").Append(Esc(row.Cells[name].Text).Replace("\n", " ")).Append("</h3><dl class=\"pairs\">");
        foreach (var c in filled.Where(c => c != name))
        {
            sb.Append("<div><dt>").Append(Esc(sheet.ColumnName(c))).Append("</dt><dd");
            Colours(row.Cells[c], sb);
            sb.Append('>').Append(Esc(row.Cells[c].Text).Replace("\n", "<br>")).Append("</dd></div>");
        }
        sb.Append("</dl></section>");
    }

    private static string Esc(string s) => WebUtility.HtmlEncode(s);
}
