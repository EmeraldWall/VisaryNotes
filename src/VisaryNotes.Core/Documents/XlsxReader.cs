using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using static VisaryNotes.Core.Localization.L;

namespace VisaryNotes.Core.Documents;

/// <summary>
/// Reads Excel workbooks (.xlsx, Office Open XML SpreadsheetML, ECMA-376): every visible sheet with its values as
/// formatted, merged cells, bold, fills and frozen rows. Formulas show the result saved in the file. Sheets are read
/// as a stream, so a large one never has to fit in memory as XML.
/// </summary>
public static class XlsxReader
{
    private static readonly XNamespace S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string Ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

    private sealed record CellStyle(string Format, bool Bold, string? Color, string? Fill);

    public static Document Read(Stream stream, string fileName)
    {
        using var package = new OfficePackage(ReadLimits.ReadAll(stream), "Excel .xlsx");
        var main = package.MainPart("xl/workbook.xml");
        var workbook = package.Xml(main);
        if (workbook?.Name != S + "workbook")
            throw new DocumentReadException(T("This file is damaged or was not downloaded completely."));
        var rels = package.Relationships(main);
        var theme = new ThemeColours(package.Xml(rels.Values.FirstOrDefault(r => r.Type.EndsWith("/theme", StringComparison.Ordinal))?.Target));
        var styles = ReadStyles(package.Xml(rels.Values.FirstOrDefault(r => r.Type.EndsWith("/styles", StringComparison.Ordinal))?.Target), theme);
        var strings = ReadStrings(package, rels.Values.FirstOrDefault(r => r.Type.EndsWith("/sharedStrings", StringComparison.Ordinal))?.Target);
        var from1904 = (string?)workbook.Element(S + "workbookPr")?.Attribute("date1904") is "1" or "true";

        var doc = new Document { Format = DocumentFormat.Sheet };
        (doc.Title, doc.Author) = package.Properties();
        var budget = new CellBudget();
        foreach (var entry in workbook.Element(S + "sheets")?.Elements(S + "sheet") ?? [])
        {
            if ((string?)entry.Attribute("state") is "hidden" or "veryHidden")
                continue;
            if (!rels.TryGetValue((string?)entry.Attribute(OfficePackage.R + "id") ?? "", out var rel) || !rel.Type.EndsWith("/worksheet", StringComparison.Ordinal))
                continue;
            using var part = package.Open(rel.Target);
            if (part is null)
                continue;
            var sheet = new Sheet { Name = (string?)entry.Attribute("name") ?? "Sheet" };
            try
            {
                ReadSheet(part, sheet, strings, styles, from1904, budget);
            }
            catch (Exception ex) when (OfficePackage.IsDamage(ex))
            {
                // The rows before the damage are fine.
                sheet.Finish([]);
                doc.Warnings.Add(T("Part of the sheet {0} is damaged and is not shown", sheet.Name));
            }
            doc.Sheets.Add(sheet);
        }
        if (string.IsNullOrWhiteSpace(doc.Title))
            doc.Title = Path.GetFileNameWithoutExtension(fileName);
        return doc;
    }

    internal static List<string> ReadStrings(OfficePackage package, string? path)
    {
        var strings = new List<string>();
        using var part = path is null ? null : package.Open(path);
        if (part is null)
            return strings;
        try
        {
            ReadStrings(part, strings);
        }
        catch (Exception ex) when (OfficePackage.IsDamage(ex))
        {
            // Cells that point past the last one read stay empty.
        }
        return strings;
    }

    private static void ReadStrings(Stream part, List<string> strings)
    {
        using var x = XmlReader.Create(part, OdtReader.SafeXml());
        var sb = new StringBuilder();
        var phonetic = 0;
        while (x.Read())
        {
            if (x.NodeType == XmlNodeType.Element)
            {
                if (x.LocalName == "si")
                {
                    sb.Clear();
                    if (x.IsEmptyElement) strings.Add("");
                }
                else if (x.LocalName == "rPh" && !x.IsEmptyElement) phonetic++;
                else if (x.LocalName == "t" && phonetic == 0 && !x.IsEmptyElement) sb.Append(ReadText(x));
            }
            else if (x.NodeType == XmlNodeType.EndElement)
            {
                if (x.LocalName == "si") strings.Add(sb.ToString());
                else if (x.LocalName == "rPh") phonetic--;
            }
        }
    }

    /// <summary>The text of a simple element, leaving the reader on its end tag.</summary>
    private static string ReadText(XmlReader x)
    {
        var sb = new StringBuilder();
        var depth = x.Depth;
        while (x.Read() && x.Depth > depth)
            if (x.NodeType is XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.SignificantWhitespace or XmlNodeType.Whitespace)
                sb.Append(x.Value);
        // Excel writes control characters as _x000D_.
        return sb.ToString().Replace("_x000D_", "", StringComparison.Ordinal);
    }

    private static List<CellStyle> ReadStyles(XElement? root, ThemeColours theme)
    {
        var plain = new CellStyle(NumberFormat.General, false, null, null);
        if (root is null)
            return [plain];
        var formats = new Dictionary<int, string>();
        foreach (var f in root.Element(S + "numFmts")?.Elements(S + "numFmt") ?? [])
            if (Int(f, "numFmtId") is { } id)
                formats[id] = (string?)f.Attribute("formatCode") ?? NumberFormat.General;
        var fonts = root.Element(S + "fonts")?.Elements(S + "font").Select(f => (Bold: On(f.Element(S + "b")), Color: Colour(f.Element(S + "color"), theme))).ToList() ?? [];
        var fills = root.Element(S + "fills")?.Elements(S + "fill").Select(f =>
        {
            var pattern = f.Element(S + "patternFill");
            return (string?)pattern?.Attribute("patternType") is null or "none" ? null : Colour(pattern!.Element(S + "fgColor"), theme);
        }).ToList() ?? [];
        var list = new List<CellStyle>();
        foreach (var xf in root.Element(S + "cellXfs")?.Elements(S + "xf") ?? [])
        {
            var number = Int(xf, "numFmtId") ?? 0;
            var font = fonts.ElementAtOrDefault(Int(xf, "fontId") ?? 0);
            list.Add(new CellStyle(formats.GetValueOrDefault(number) ?? NumberFormat.BuiltIn(number), font.Bold, font.Color, fills.ElementAtOrDefault(Int(xf, "fillId") ?? 0)));
        }
        return list.Count > 0 ? list : [plain];
    }

    private static bool On(XElement? e) => e is not null && (string?)e.Attribute("val") is not ("0" or "false");

    private static int? Int(XElement e, string name) => int.TryParse((string?)e.Attribute(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;

    private static string? Colour(XElement? e, ThemeColours theme)
    {
        if (e is null)
            return null;
        string? rgb = (string?)e.Attribute("rgb") is { Length: 8 } argb ? argb[2..].ToUpperInvariant()
            : Int(e, "theme") is { } t ? theme.ByIndex(t)
            : Int(e, "indexed") is { } i ? OldPalette.Colour(i) : null;
        if (rgb is null || !rgb.All(Uri.IsHexDigit))
            return null;
        _ = double.TryParse((string?)e.Attribute("tint"), NumberStyles.Float, CultureInfo.InvariantCulture, out var tint);
        return ThemeColours.Tint(rgb, tint);
    }

    private static void ReadSheet(Stream part, Sheet sheet, List<string> strings, List<CellStyle> styles, bool from1904, CellBudget budget)
    {
        var merges = new List<(int, int, int, int)>();
        using var x = XmlReader.Create(part, OdtReader.SafeXml());
        SheetRow? row = null;
        var rowNumber = 0;
        var nextColumn = 0;
        while (x.Read())
        {
            if (x.NodeType != XmlNodeType.Element || x.NamespaceURI != Ns)
                continue;
            switch (x.LocalName)
            {
                case "pane" when x.GetAttribute("state") is "frozen" or "frozenSplit":
                    sheet.FrozenRows = (int)Number(x.GetAttribute("ySplit"));
                    sheet.FrozenColumns = (int)Number(x.GetAttribute("xSplit"));
                    break;
                case "col":
                    var from = (int)Number(x.GetAttribute("min"));
                    var to = Math.Min((int)Number(x.GetAttribute("max")), CellBudget.MaxColumns);
                    for (var c = from; c >= 1 && c <= to; c++)
                    {
                        if (x.GetAttribute("hidden") is "1" or "true") sheet.HiddenColumns.Add(c - 1);
                        else if (x.GetAttribute("width") is { } w) sheet.Widths[c - 1] = Number(w);
                    }
                    break;
                case "row":
                    rowNumber = x.GetAttribute("r") is { } r ? (int)Number(r) : rowNumber + 1;
                    nextColumn = 0;
                    row = null;
                    if (x.GetAttribute("hidden") is "1" or "true")
                    {
                        sheet.HiddenRows.Add(rowNumber);
                        if (!x.IsEmptyElement)
                            Skip(x);
                    }
                    else if (budget.Spent)
                    {
                        sheet.Cut = true;
                    }
                    else
                    {
                        row = new SheetRow(rowNumber, []);
                    }
                    break;
                case "c" when row is not null:
                    var column = x.GetAttribute("r") is { } reference ? Column(reference) : nextColumn;
                    nextColumn = column + 1;
                    var style = styles.ElementAtOrDefault((int)Number(x.GetAttribute("s"))) ?? styles[0];
                    var cell = ReadCell(x, strings, style, from1904);
                    if (cell is null || column >= CellBudget.MaxColumns)
                        break;
                    if (!budget.Take())
                    {
                        sheet.Cut = true;
                        break;
                    }
                    if (row.Cells.Count == 0)
                        sheet.Rows.Add(row);
                    row.Cells[column] = cell;
                    break;
                case "mergeCell" when x.GetAttribute("ref")?.Split(':') is [var a, var b]:
                    merges.Add((RowOf(a), Column(a), RowOf(b) - RowOf(a) + 1, Column(b) - Column(a) + 1));
                    break;
            }
        }
        sheet.Finish(merges);
    }

    private static void Skip(XmlReader x)
    {
        var depth = x.Depth;
        while (x.Read() && x.Depth > depth) { }
    }

    /// <summary>A cell with something to show, or null. A coloured cell without text counts: it may be a status.</summary>
    private static SheetCell? ReadCell(XmlReader x, List<string> strings, CellStyle style, bool from1904)
    {
        var type = x.GetAttribute("t") ?? "n";
        string? value = null, formula = null;
        var inline = new StringBuilder();
        if (!x.IsEmptyElement)
        {
            var depth = x.Depth;
            while (x.Read() && x.Depth > depth)
            {
                if (x.NodeType != XmlNodeType.Element || x.IsEmptyElement)
                    continue;
                if (x.LocalName == "v") value = ReadText(x);
                else if (x.LocalName == "t") inline.Append(ReadText(x));
                else if (x.LocalName == "f") formula = ReadText(x);
                else if (x.LocalName == "rPh") Skip(x);
            }
        }
        var number = false;
        var text = "";
        switch (type)
        {
            case "s":
                text = int.TryParse(value, out var i) && i >= 0 && i < strings.Count ? NumberFormat.FormatText(strings[i], style.Format) : "";
                break;
            case "inlineStr":
                text = inline.ToString();
                break;
            case "str":
                text = NumberFormat.FormatText(value ?? "", style.Format);
                break;
            case "b":
                text = value == "1" ? "TRUE" : "FALSE";
                break;
            case "e":
                text = value ?? "";
                break;
            case "d":
                text = DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? NumberFormat.Format(date.ToOADate(), style.Format, false) : value ?? "";
                number = true;
                break;
            default:
                if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
                {
                    text = NumberFormat.Format(v, style.Format, from1904);
                    number = true;
                }
                else if (!string.IsNullOrEmpty(formula))
                {
                    // Some programs save formulas without their results. An empty cell would hide that something is missing.
                    text = "=" + formula;
                }
                break;
        }
        if (text.Length == 0 && (style.Fill is null || style.Fill == "FFFFFF"))
            return null;
        return new SheetCell(text) { IsNumber = number, Bold = style.Bold, Fill = style.Fill == "FFFFFF" ? null : style.Fill, Color = style.Color is null or "000000" ? null : style.Color };
    }

    private static double Number(string? s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;

    /// <summary>"AB12" is column 27, counted from 0.</summary>
    internal static int Column(string reference)
    {
        var c = 0;
        foreach (var ch in reference.TakeWhile(char.IsAsciiLetter))
            c = Math.Min(c * 26 + (char.ToUpperInvariant(ch) - 'A' + 1), 1_000_000);
        return Math.Max(0, c - 1);
    }

    internal static int RowOf(string reference) => int.TryParse(reference.AsSpan(reference.TakeWhile(char.IsAsciiLetter).Count()), out var r) ? r : 0;
}

/// <summary>The numbered colours older Excel files use.</summary>
internal static class OldPalette
{
    private static readonly string[] Colours =
    [
        "000000", "FFFFFF", "FF0000", "00FF00", "0000FF", "FFFF00", "FF00FF", "00FFFF", "800000", "008000", "000080", "808000", "800080", "008080", "C0C0C0", "808080",
        "9999FF", "993366", "FFFFCC", "CCFFFF", "660066", "FF8080", "0066CC", "CCCCFF", "000080", "FF00FF", "FFFF00", "00FFFF", "800080", "800000", "008080", "0000FF",
        "00CCFF", "CCFFFF", "CCFFCC", "FFFF99", "99CCFF", "FF99CC", "CC99FF", "FFCC99", "3366FF", "33CCCC", "99CC00", "FFCC00", "FF9900", "FF6600", "666699", "969696",
        "003366", "339966", "003300", "333300", "993300", "993366", "333399", "333333"
    ];

    /// <summary>Numbers 0 to 7 repeat 8 to 15; 64 and up mean the system's own colours.</summary>
    public static string? Colour(int index) => index is >= 0 and < 8 ? Colours[index] : index is >= 8 and < 64 ? Colours[index - 8] : null;
}
