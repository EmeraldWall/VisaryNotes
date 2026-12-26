using System.Text;
using static VisaryNotes.Core.Documents.LittleEndian;
using static VisaryNotes.Core.Localization.L;

namespace VisaryNotes.Core.Documents;

/// <summary>
/// Reads older Excel workbooks (.xls, BIFF8 as written by Excel 97 to 2003, [MS-XLS]): the same values, formats,
/// merged cells, bold, fills and frozen rows as <see cref="XlsxReader"/>.
/// </summary>
public static class XlsReader
{
    private const int Continue = 0x3C, Eof = 0x0A;

    private sealed record CellStyle(string Format, bool Bold, string? Color, string? Fill);

    public static Document Read(Stream stream, string fileName)
    {
        var file = new CompoundFile(ReadLimits.ReadAll(stream));
        var data = file.Stream("Workbook") ?? file.Stream("Book") ?? throw new DocumentReadException(T("This file is damaged or was not downloaded completely."));
        if (U16(data, 0) != 0x809 || U16(data, 4) != 0x600)
            throw new DocumentReadException(T("This workbook was made by a version of Excel from before 1997, which is not supported."));

        var doc = new Document { Format = DocumentFormat.Sheet, Title = Path.GetFileNameWithoutExtension(fileName) };
        var strings = new List<string>();
        var formats = new Dictionary<int, string>();
        var fonts = new List<(bool Bold, int Color)>();
        var xfs = new List<(int Font, int Format, int Fill)>();
        var sheets = new List<(int At, string Name)>();
        var palette = new Dictionary<int, string>();
        var from1904 = false;

        for (var at = 0; Next(data, at, out var type, out var start, out var length); at = start + length)
        {
            if (type == Eof)
                break;
            switch (type)
            {
                case 0x2F:
                    throw new DocumentReadException(T("This file is password protected. Ask the sender for a copy without a password."));
                case 0x22:
                    from1904 = U16(data, start) == 1;
                    break;
                case 0x85 when data[start + 5] == 0 && (data[start + 4] & 3) == 0:
                    sheets.Add((I32(data, start), Text(data, start + 7, data[start + 6], out _)));
                    break;
                case 0x31:
                    fonts.Add((U16(data, start + 6) >= 600, U16(data, start + 4)));
                    break;
                case 0x41E:
                    formats[U16(data, start)] = Text(data, start + 4, U16(data, start + 2), out _);
                    break;
                case 0xE0:
                    var solid = (I32(data, start + 14) >>> 26 & 0x3F) == 1;
                    xfs.Add((U16(data, start), U16(data, start + 2), solid ? U16(data, start + 18) & 0x7F : -1));
                    break;
                case 0x92:
                    for (var i = 0; i < Math.Min(56, U16(data, start)); i++)
                        palette[i + 8] = $"{data[start + 2 + i * 4]:X2}{data[start + 3 + i * 4]:X2}{data[start + 4 + i * 4]:X2}";
                    break;
                case 0xFC:
                    ReadStrings(data, start, length, strings);
                    break;
            }
        }

        string? Colour(int index) => palette.GetValueOrDefault(index) ?? OldPalette.Colour(index);
        var styles = xfs.Select(x =>
        {
            // Font 4 does not exist: the numbers skip it.
            var font = fonts.ElementAtOrDefault(x.Font > 4 ? x.Font - 1 : x.Font);
            return new CellStyle(formats.GetValueOrDefault(x.Format) ?? NumberFormat.BuiltIn(x.Format), font.Bold, font.Color == 0x7FFF ? null : Colour(font.Color), x.Fill < 0 ? null : Colour(x.Fill));
        }).ToList();
        var budget = new CellBudget();
        foreach (var (at, name) in sheets)
        {
            if (at < 0 || at >= data.Length)
                continue;
            var sheet = new Sheet { Name = name };
            ReadSheet(data, at, sheet, strings, styles, from1904, budget);
            doc.Sheets.Add(sheet);
        }
        return doc;
    }

    private static bool Next(byte[] d, int at, out int type, out int start, out int length)
    {
        type = U16(d, at);
        length = U16(d, at + 2);
        start = at + 4;
        return at >= 0 && start + length <= d.Length && at + 4 <= d.Length;
    }

    /// <summary>A string that starts with its flags byte: one or two bytes a character, maybe with formatting after it.</summary>
    private static string Text(byte[] d, int at, int count, out int next)
    {
        var wide = at < d.Length && (d[at] & 1) != 0;
        var bytes = Math.Min(wide ? count * 2 : count, Math.Max(0, d.Length - at - 1));
        next = at + 1 + bytes;
        return (wide ? Encoding.Unicode : Encoding.Latin1).GetString(d, at + 1, bytes);
    }

    /// <summary>The shared strings run on through CONTINUE records, which may break a string anywhere.</summary>
    private static void ReadStrings(byte[] d, int start, int length, List<string> strings)
    {
        var chunks = new List<(int Start, int End)> { (start + 8, start + length) };
        for (var at = start + length; Next(d, at, out var type, out var s, out var l) && type == Continue; at = s + l)
            chunks.Add((s, s + l));
        var unique = I32(d, start + 4);
        var chunk = 0;
        var p = chunks[0].Start;

        bool Ready()
        {
            while (chunk < chunks.Count && p >= chunks[chunk].End)
            {
                var over = p - chunks[chunk].End;
                if (++chunk < chunks.Count)
                    p = chunks[chunk].Start + over;
            }
            return chunk < chunks.Count;
        }
        void Skip(int bytes)
        {
            while (bytes > 0 && Ready())
            {
                var step = Math.Min(bytes, chunks[chunk].End - p);
                p += step;
                bytes -= step;
            }
        }

        var sb = new StringBuilder();
        while (strings.Count < unique && Ready())
        {
            var count = U16(d, p);
            var flags = d[p + 2];
            p += 3;
            var runs = 0;
            var extra = 0;
            if ((flags & 8) != 0) { runs = U16(d, p); p += 2; }
            if ((flags & 4) != 0) { extra = I32(d, p); p += 4; }
            var wide = (flags & 1) != 0;
            sb.Clear();
            while (count > 0)
            {
                if (p >= chunks[chunk].End)
                {
                    if (!Ready()) break;
                    // A string that goes on in the next record says again how wide its characters are.
                    wide = (d[p++] & 1) != 0;
                }
                var here = Math.Min(count, (chunks[chunk].End - p) / (wide ? 2 : 1));
                if (here == 0) { p = chunks[chunk].End; continue; }
                sb.Append((wide ? Encoding.Unicode : Encoding.Latin1).GetString(d, p, wide ? here * 2 : here));
                p += wide ? here * 2 : here;
                count -= here;
            }
            strings.Add(sb.ToString());
            Skip(runs * 4 + Math.Max(0, extra));
        }
    }

    private static void ReadSheet(byte[] d, int at, Sheet sheet, List<string> strings, List<CellStyle> styles, bool from1904, CellBudget budget)
    {
        var rows = new SortedDictionary<int, SheetRow>();
        var hidden = new HashSet<int>();
        var merges = new List<(int, int, int, int)>();
        var frozen = false;
        (int Row, int Column, CellStyle Style)? pending = null;
        var depth = 0;

        void Put(int row, int column, CellStyle style, string text, bool number)
        {
            if (text.Length == 0 && (style.Fill is null || style.Fill == "FFFFFF") || column >= CellBudget.MaxColumns)
                return;
            if (!budget.Take())
            {
                sheet.Cut = true;
                return;
            }
            if (!rows.TryGetValue(row, out var r))
                rows[row] = r = new SheetRow(row + 1, []);
            r.Cells[column] = new SheetCell(text) { IsNumber = number, Bold = style.Bold, Fill = style.Fill == "FFFFFF" ? null : style.Fill, Color = style.Color is null or "000000" ? null : style.Color };
        }
        CellStyle Style(int i) => styles.ElementAtOrDefault(i) ?? new CellStyle(NumberFormat.General, false, null, null);

        for (; Next(d, at, out var type, out var s, out var length); at = s + length)
        {
            if (type == 0x809) depth++;
            if (type == Eof && --depth <= 0)
                break;
            // Charts inside the sheet are streams of their own.
            if (depth > 1)
                continue;
            var row = U16(d, s);
            var column = U16(d, s + 2);
            var style = Style(U16(d, s + 4));
            switch (type)
            {
                case 0x208 when (U16(d, s + 12) & 0x20) != 0:
                    hidden.Add(row);
                    break;
                case 0x7D:
                    for (var c = row; c <= Math.Min(column, CellBudget.MaxColumns - 1); c++)
                    {
                        if ((U16(d, s + 8) & 1) != 0) sheet.HiddenColumns.Add(c);
                        else sheet.Widths[c] = U16(d, s + 4) / 256.0;
                    }
                    break;
                case 0x23E:
                    frozen = (U16(d, s) & 8) != 0;
                    break;
                case 0x41 when frozen:
                    sheet.FrozenColumns = U16(d, s);
                    sheet.FrozenRows = U16(d, s + 2);
                    break;
                case 0xFD:
                    var index = I32(d, s + 6);
                    Put(row, column, style, index >= 0 && index < strings.Count ? NumberFormat.FormatText(strings[index], style.Format) : "", false);
                    break;
                case 0x204:
                    Put(row, column, style, Text(d, s + 8, U16(d, s + 6), out _), false);
                    break;
                case 0x203:
                    Put(row, column, style, NumberFormat.Format(F64(d, s + 6), style.Format, from1904), true);
                    break;
                case 0x27E:
                    Put(row, column, style, NumberFormat.Format(Rk(I32(d, s + 6)), style.Format, from1904), true);
                    break;
                case 0xBD:
                    for (var i = 0; 4 + i * 6 + 6 <= length - 2; i++)
                    {
                        var st = Style(U16(d, s + 4 + i * 6));
                        Put(row, column + i, st, NumberFormat.Format(Rk(I32(d, s + 6 + i * 6)), st.Format, from1904), true);
                    }
                    break;
                case 0x205:
                    Put(row, column, style, d[s + 7] == 0 ? d[s + 6] == 1 ? "TRUE" : "FALSE" : Error(d[s + 6]), false);
                    break;
                case 0x201:
                    Put(row, column, style, "", false);
                    break;
                case 0xBE:
                    for (var i = 0; 4 + i * 2 + 2 <= length - 2; i++)
                        Put(row, column + i, Style(U16(d, s + 4 + i * 2)), "", false);
                    break;
                case 0x06:
                    if (U16(d, s + 12) != 0xFFFF)
                        Put(row, column, style, NumberFormat.Format(F64(d, s + 6), style.Format, from1904), true);
                    else if (d[s + 6] == 0)
                        pending = (row, column, style);
                    else if (d[s + 6] == 1)
                        Put(row, column, style, d[s + 8] == 1 ? "TRUE" : "FALSE", false);
                    else if (d[s + 6] == 2)
                        Put(row, column, style, Error(d[s + 8]), false);
                    break;
                case 0x207 when pending is { } p:
                    Put(p.Row, p.Column, p.Style, NumberFormat.FormatText(Text(d, s + 2, U16(d, s), out _), p.Style.Format), false);
                    pending = null;
                    break;
                case 0xE5:
                    for (var i = 0; i < U16(d, s); i++)
                    {
                        var m = s + 2 + i * 8;
                        merges.Add((U16(d, m) + 1, U16(d, m + 4), U16(d, m + 2) - U16(d, m) + 1, U16(d, m + 6) - U16(d, m + 4) + 1));
                    }
                    break;
            }
        }
        sheet.Rows.AddRange(rows.Where(r => !hidden.Contains(r.Key)).Select(r => r.Value));
        sheet.Finish(merges);
    }

    /// <summary>A number packed into 30 bits, either whole or the top of a double, maybe times a hundred.</summary>
    private static double Rk(int rk)
    {
        var v = (rk & 2) != 0 ? rk >> 2 : BitConverter.Int64BitsToDouble((long)(rk & ~3) << 32);
        return (rk & 1) != 0 ? v / 100 : v;
    }

    private static string Error(int code) => code switch
    {
        0x00 => "#NULL!", 0x07 => "#DIV/0!", 0x0F => "#VALUE!", 0x17 => "#REF!", 0x1D => "#NAME?", 0x24 => "#NUM!", _ => "#N/A"
    };
}

/// <summary>Reads .csv and .tsv files, finding the separator from the first lines.</summary>
public static class CsvReader
{
    public static Document Read(Stream stream, string fileName)
    {
        var (text, _) = PlainTextReader.Decode(ReadLimits.ReadAll(stream));
        var doc = new Document { Format = DocumentFormat.Sheet, Title = Path.GetFileNameWithoutExtension(fileName) };
        var sheet = new Sheet { Name = doc.Title };
        var budget = new CellBudget();
        var separator = Separator(text);
        // Some programs name the separator on a first line of its own.
        var at = text.StartsWith("sep=", StringComparison.OrdinalIgnoreCase) ? text.IndexOf('\n') + 1 : 0;
        for (var number = 1; at < text.Length; number++)
        {
            if (budget.Spent)
            {
                sheet.Cut = true;
                break;
            }
            var row = new SheetRow(number, []);
            var column = 0;
            foreach (var field in Line(text, ref at, separator))
            {
                if (field.Length > 0 && column < CellBudget.MaxColumns && budget.Take())
                    row.Cells[column] = new SheetCell(field) { IsNumber = IsNumber(field) };
                column++;
            }
            if (row.Cells.Count > 0)
                sheet.Rows.Add(row);
        }
        doc.Sheets.Add(sheet);
        return doc;
    }

    private static bool IsNumber(string s) =>
        s.Any(char.IsAsciiDigit) && s.All(c => char.IsAsciiDigit(c) || c is '.' or ',' or '-' or '+' or '%' or ' ' or '(' or ')' or '\u20B9' or '$');

    private static List<string> Line(string t, ref int at, char separator)
    {
        var fields = new List<string>();
        var sb = new StringBuilder();
        while (true)
        {
            if (at < t.Length && t[at] == '"' && sb.Length == 0)
            {
                for (at++; at < t.Length; at++)
                {
                    if (t[at] != '"') sb.Append(t[at]);
                    else if (at + 1 < t.Length && t[at + 1] == '"') sb.Append(t[++at]);
                    else { at++; break; }
                }
            }
            while (at < t.Length && t[at] != separator && t[at] is not ('\n' or '\r'))
                sb.Append(t[at++]);
            fields.Add(sb.ToString().Trim());
            sb.Clear();
            if (at < t.Length && t[at] == separator)
            {
                at++;
                continue;
            }
            if (at < t.Length && t[at] == '\r') at++;
            if (at < t.Length && t[at] == '\n') at++;
            return fields;
        }
    }

    private static char Separator(string text)
    {
        if (text.StartsWith("sep=", StringComparison.OrdinalIgnoreCase) && text.Length > 4)
            return text[4];
        var lines = text.Split('\n').Where(l => l.Trim().Length > 0).Take(10).ToList();
        // The right one appears, and the same number of times on most lines.
        return new[] { ',', ';', '\t', '|' }
            .Select(c => (c, counts: lines.Select(l => Outside(l, c)).ToList()))
            .Where(x => x.counts.Count > 0 && x.counts[0] > 0)
            .OrderByDescending(x => x.counts.Count(n => n == x.counts[0])).ThenByDescending(x => x.counts[0])
            .Select(x => x.c).FirstOrDefault(',');
    }

    private static int Outside(string line, char c)
    {
        var quoted = false;
        var n = 0;
        foreach (var ch in line)
        {
            if (ch == '"') quoted = !quoted;
            else if (ch == c && !quoted) n++;
        }
        return n;
    }
}
