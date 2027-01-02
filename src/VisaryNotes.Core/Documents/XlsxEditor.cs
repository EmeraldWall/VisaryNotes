using System.Globalization;
using System.Xml.Linq;
using static VisaryNotes.Core.Localization.L;

namespace VisaryNotes.Core.Documents;

/// <summary>A change the file does not allow, or that was typed wrong. The message says which, in plain words.</summary>
public sealed class EditRefusedException(string message) : Exception(message);

/// <summary>What is typed into a cell. The place is the sheet as shown (from 0), the row number (from 1) and the column (from 0).</summary>
public sealed record CellEdit(int Sheet, int Row, int Column, string Text);

/// <param name="Unknown">Formulas that depend on the change but use something only a full spreadsheet program can work out.</param>
public sealed record SheetEdit(byte[] File, int Unknown);

/// <summary>
/// Changes cells of an Excel workbook (.xlsx). Only the changed cells and the results that depend on them are written;
/// everything else in the file stays as it was. Results are worked out here, and Excel is told to do so again itself.
/// </summary>
public sealed class XlsxEditor
{
    private static readonly XNamespace S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace Types = "http://schemas.openxmlformats.org/package/2006/content-types";
    /// <summary>A workbook is held as XML while it is changed, which takes about ten times its size.</summary>
    private const long MostXml = 40L * 1024 * 1024;
    /// <summary>A running balance hangs on the row above it, and so on to the top: one step deeper for every row.</summary>
    private const int Stack = 256 * 1024 * 1024;

    private sealed class Part(string name, string path, XElement root, bool shown)
    {
        public string Name { get; } = name;
        public string Path { get; } = path;
        public XElement Root { get; } = root;
        public bool Shown { get; } = shown;
        public Dictionary<(int Row, int Column), XElement> Cells { get; } = [];
        public int Rows, Columns;
        public bool Changed;
    }

    private enum State { Visiting, Same, New, Unknown }

    private readonly OfficePackage _package;
    private readonly byte[] _file;
    private readonly string _main;
    private readonly XElement _workbook;
    private readonly Dictionary<string, OfficePackage.Relationship> _rels;
    private readonly List<Part> _sheets = [];
    private readonly List<string> _strings;
    private readonly XElement? _styles;
    private readonly Dictionary<(int, int, int), (State State, object? Value)> _results = [];
    private readonly Dictionary<(int Sheet, string Id), (int Row, int Column, string Formula)> _shared = [];
    private readonly Calculator _calculator;
    private int _unknown;

    private XlsxEditor(byte[] file, OfficePackage package)
    {
        (_file, _package) = (file, package);
        _main = package.MainPart("xl/workbook.xml");
        _workbook = package.Xml(_main) ?? throw new EditRefusedException(T("This file cannot be changed here."));
        // Old Mac workbooks count days from 1904, which the calculator does not.
        if ((string?)_workbook.Element(S + "workbookPr")?.Attribute("date1904") is "1" or "true")
            throw new EditRefusedException(T("This file cannot be changed here."));
        _rels = package.Relationships(_main);
        string? Target(string type) => _rels.Values.FirstOrDefault(r => r.Type.EndsWith(type, StringComparison.Ordinal))?.Target;
        _strings = XlsxReader.ReadStrings(package, Target("/sharedStrings"));
        _styles = package.Xml(Target("/styles"));
        if (package.Size(p => p.Contains("/worksheets/", StringComparison.Ordinal)) > MostXml)
            throw new EditRefusedException(T("This workbook is too large to change on a phone."));
        foreach (var entry in _workbook.Element(S + "sheets")?.Elements(S + "sheet") ?? [])
        {
            if (!_rels.TryGetValue((string?)entry.Attribute(OfficePackage.R + "id") ?? "", out var rel) || !rel.Type.EndsWith("/worksheet", StringComparison.Ordinal) || package.Xml(rel.Target) is not { } root)
                continue;
            var part = new Part((string?)entry.Attribute("name") ?? "", rel.Target, root, (string?)entry.Attribute("state") is not ("hidden" or "veryHidden"));
            Place(part, _sheets.Count);
            _sheets.Add(part);
        }
        _calculator = new Calculator(ValueOf, s => (_sheets[s].Rows, _sheets[s].Columns));
    }

    /// <summary>Makes changes to a workbook, one after another, and works out the results once at the end.</summary>
    /// <exception cref="EditRefusedException">A change is not possible.</exception>
    public static SheetEdit Apply(byte[] file, IReadOnlyList<CellEdit> edits)
    {
        using var package = new OfficePackage(file, "Excel .xlsx");
        var editor = new XlsxEditor(file, package);
        foreach (var edit in edits)
            editor.Change(edit);
        Deep(editor.Calculate);
        return new SheetEdit(editor.Save(), editor._unknown);
    }

    /// <summary>What a cell holds, as it would be typed: its formula, or its value without the formatting.</summary>
    public static string Typed(byte[] file, int sheet, int row, int column)
    {
        using var package = new OfficePackage(file, "Excel .xlsx");
        var editor = new XlsxEditor(file, package);
        var part = editor.Shown(sheet);
        if (!editor._sheets[part].Cells.TryGetValue((row - 1, column), out var cell))
            return "";
        if (editor.FormulaOf(part, row - 1, column, cell) is { } formula)
            return "=" + formula;
        return editor.Stored(cell) switch
        {
            double d when editor.IsDate(cell) => TypedDate(d),
            double d => d.ToString("G15", CultureInfo.InvariantCulture) is var g && g.Contains('E') ? d.ToString("0.###############", CultureInfo.InvariantCulture) : g,
            bool b => b ? "TRUE" : "FALSE",
            CellError e => e.Code,
            string s => s,
            _ => ""
        };
    }

    private static void Deep(Action work)
    {
        Exception? failed = null;
        var thread = new Thread(() =>
        {
            try { work(); }
            catch (Exception ex) { failed = ex; }
        }, Stack);
        thread.Start();
        thread.Join();
        if (failed is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failed);
    }

    /// <summary>Finds every cell by its place. Cells may leave out their reference, and then follow the one before.</summary>
    private void Place(Part part, int index)
    {
        var row = -1;
        foreach (var r in part.Root.Element(S + "sheetData")?.Elements(S + "row") ?? [])
        {
            row = (int?)r.Attribute("r") - 1 ?? row + 1;
            var column = -1;
            foreach (var c in r.Elements(S + "c"))
            {
                column = (string?)c.Attribute("r") is { } at ? XlsxReader.Column(at) : column + 1;
                part.Cells[(row, column)] = c;
                part.Rows = Math.Max(part.Rows, row + 1);
                part.Columns = Math.Max(part.Columns, column + 1);
                if (c.Element(S + "f") is { } f && (string?)f.Attribute("t") == "shared" && f.Value.Length > 0)
                    _shared[(index, (string?)f.Attribute("si") ?? "")] = (row, column, f.Value);
            }
        }
    }

    /// <summary>The place of a sheet among all of them, hidden ones too, from its place among those shown.</summary>
    private int Shown(int sheet)
    {
        for (var i = 0; i < _sheets.Count; i++)
            if (_sheets[i].Shown && sheet-- == 0)
                return i;
        throw new EditRefusedException(T("This file cannot be changed here."));
    }

    private string? FormulaOf(int sheet, int row, int column, XElement cell)
    {
        if (cell.Element(S + "f") is not { } f)
            return null;
        if ((string?)f.Attribute("t") == "shared" && f.Value.Length == 0)
            return _shared.TryGetValue((sheet, (string?)f.Attribute("si") ?? ""), out var from) ? FormulaParser.Move(from.Formula, row - from.Row, column - from.Column) : "";
        return f.Value;
    }

    private object? Stored(XElement cell)
    {
        var v = cell.Element(S + "v")?.Value;
        return (string?)cell.Attribute("t") switch
        {
            "s" => int.TryParse(v, out var i) && i >= 0 && i < _strings.Count ? _strings[i] : "",
            "inlineStr" => string.Concat(cell.Descendants(S + "t").Where(t => t.Parent!.Name != S + "rPh").Select(t => t.Value)),
            "str" => v ?? "",
            "b" => v == "1",
            "e" => new CellError(v ?? "#VALUE!"),
            "d" => DateTime.TryParse(v, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date.ToOADate() : null,
            _ => double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null
        };
    }

    // Changing a cell

    private void Change(CellEdit edit)
    {
        var index = Shown(edit.Sheet);
        var part = _sheets[index];
        var (row, column) = (edit.Row - 1, edit.Column);
        part.Cells.TryGetValue((row, column), out var cell);
        if (Protected(part, cell))
            throw new EditRefusedException(T("This sheet is protected, so this cell cannot be changed."));
        foreach (var f in part.Root.Descendants(S + "f"))
            if ((string?)f.Attribute("t") is "array" or "dataTable" && Inside((string?)f.Attribute("ref"), row, column))
                throw new EditRefusedException(T("This cell is part of a formula that fills several cells. Change it in Excel."));
        if (IsTableHeading(part, row, column))
            throw new EditRefusedException(T("This is the heading of an Excel table. Change it in Excel."));

        cell ??= Add(part, row, column);
        var shared = cell.Element(S + "f") is { } own && (string?)own.Attribute("t") == "shared" && own.Value.Length > 0 ? (string?)own.Attribute("si") : null;
        if (shared is not null)
            Unshare(index, shared);

        cell.Elements().Where(e => e.Name == S + "f" || e.Name == S + "v" || e.Name == S + "is").Remove();
        cell.SetAttributeValue("t", null);
        cell.SetAttributeValue("cm", null);
        cell.SetAttributeValue("vm", null);
        part.Changed = true;
        _results[(index, row, column)] = (State.New, null);

        var text = edit.Text;
        if (text.Length == 0)
            return;
        if (text[0] == '=' && text.Length > 1)
        {
            var formula = text[1..].Trim();
            try
            {
                Parse(formula, index);
            }
            catch (FormatException)
            {
                throw new EditRefusedException(T("This formula is not complete. Check its brackets, commas and quotes."));
            }
            catch (UnknownFormulaException)
            {
                // Excel may know it.
            }
            cell.AddFirst(new XElement(S + "f", formula));
            _results.Remove((index, row, column));
            _typed.Add((index, row, column));
            return;
        }
        if (Value(text, IsDate(cell)) is { } value)
        {
            Write(cell, value);
            return;
        }
        cell.SetAttributeValue("t", "inlineStr");
        cell.Add(new XElement(S + "is", new XElement(S + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), text)));
    }

    private readonly HashSet<(int, int, int)> _typed = [];

    /// <summary>A number, date or TRUE and FALSE as people type them: 1,25,000 and 12.5% are numbers. Null for plain text.</summary>
    private static object? Value(string text, bool date)
    {
        var t = text.Trim();
        if (bool.TryParse(t, out var b))
            return b;
        // A number that starts with 0 is a phone, roll or account number, and would lose the 0.
        if (t.Length > 1 && t[0] == '0' && char.IsAsciiDigit(t[1]) && !date)
            return null;
        if (date && TimeSpan.TryParseExact(t, [@"h\:mm", @"hh\:mm", @"h\:mm\:ss", @"hh\:mm\:ss"], CultureInfo.InvariantCulture, out var time))
            return time.TotalDays;
        if (date && DateTime.TryParseExact(t, ["d/M/yyyy", "d-M-yyyy", "d.M.yyyy", "yyyy-M-d", "d/M/yy", "d MMM yyyy", "d/M/yyyy H:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
            return day.ToOADate();
        var percent = t.EndsWith('%');
        if (percent)
            t = t[..^1];
        // More digits than a number can hold are an account or card number.
        if (t.Count(char.IsAsciiDigit) > 15 || t.Contains(",,", StringComparison.Ordinal) || t.StartsWith(',') || t.EndsWith(','))
            return null;
        return double.TryParse(t, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var d) ? percent ? d / 100 : d : null;
    }

    private static string TypedDate(double serial) =>
        serial is >= 0 and < 1 ? TimeSpan.FromDays(serial).ToString(@"h\:mm", CultureInfo.InvariantCulture) : serial is >= 1 and < 2958466 ? DateTime.FromOADate(serial).ToString(serial % 1 == 0 ? "d/M/yyyy" : "d/M/yyyy H:mm", CultureInfo.InvariantCulture) : serial.ToString(CultureInfo.InvariantCulture);

    private static void Write(XElement cell, object? value)
    {
        cell.Elements(S + "v").Remove();
        cell.Elements(S + "is").Remove();
        cell.SetAttributeValue("t", value switch { string => "str", bool => "b", CellError => "e", _ => null });
        var text = value switch { double d => d.ToString("R", CultureInfo.InvariantCulture), bool b => b ? "1" : "0", CellError e => e.Code, string s => s, _ => null };
        if (text is null)
            return;
        var v = new XElement(S + "v", text);
        if (cell.Element(S + "f") is { } f)
            f.AddAfterSelf(v);
        else
            cell.AddFirst(v);
    }

    /// <summary>Rows and cells have to stay in order in the file.</summary>
    private static XElement Add(Part part, int row, int column)
    {
        var data = part.Root.Element(S + "sheetData") ?? throw new EditRefusedException(T("This file cannot be changed here."));
        XElement? line = null, before = null;
        var n = -1;
        foreach (var r in data.Elements(S + "row"))
        {
            n = (int?)r.Attribute("r") - 1 ?? n + 1;
            if (n == row) line = r;
            if (n >= row) break;
            before = r;
        }
        if (line is null)
        {
            line = new XElement(S + "row", new XAttribute("r", row + 1));
            if (before is null) data.AddFirst(line);
            else before.AddAfterSelf(line);
        }
        line.SetAttributeValue("spans", null);
        var left = part.Cells.Where(c => c.Key.Row == row && c.Key.Column < column).OrderBy(c => c.Key.Column).Select(c => c.Value).LastOrDefault();
        var cell = new XElement(S + "c", new XAttribute("r", Sheet.Letter(column) + (row + 1).ToString(CultureInfo.InvariantCulture)));
        // A new cell looks like the one above it, so a date or an amount added below a list is shown like the others.
        if (part.Cells.TryGetValue((row - 1, column), out var above) && above.Attribute("s") is { } style)
            cell.SetAttributeValue("s", style.Value);
        else if (line.Attribute("customFormat") is not null && line.Attribute("s") is { } whole)
            cell.SetAttributeValue("s", whole.Value);
        if (left is null) line.AddFirst(cell);
        else left.AddAfterSelf(cell);
        part.Cells[(row, column)] = cell;
        part.Rows = Math.Max(part.Rows, row + 1);
        part.Columns = Math.Max(part.Columns, column + 1);
        if (part.Root.Element(S + "dimension") is { } dimension)
            dimension.SetAttributeValue("ref", $"A1:{Sheet.Letter(part.Columns - 1)}{part.Rows}");
        return cell;
    }

    /// <summary>Gives every cell of a shared formula its own copy, before the one that holds the text goes.</summary>
    private void Unshare(int sheet, string id)
    {
        foreach (var ((row, column), cell) in _sheets[sheet].Cells)
            if (cell.Element(S + "f") is { } f && (string?)f.Attribute("t") == "shared" && (string?)f.Attribute("si") == id)
                f.ReplaceWith(new XElement(S + "f", FormulaOf(sheet, row, column, cell)));
        _shared.Remove((sheet, id));
    }

    private XElement? StyleOf(XElement? cell) =>
        _styles?.Element(S + "cellXfs")?.Elements(S + "xf").ElementAtOrDefault((int?)cell?.Attribute("s") ?? 0);

    private bool IsDate(XElement cell)
    {
        if (StyleOf(cell) is not { } style || (int?)style.Attribute("numFmtId") is not { } id)
            return false;
        var code = (string?)_styles!.Element(S + "numFmts")?.Elements(S + "numFmt").FirstOrDefault(f => (int?)f.Attribute("numFmtId") == id)?.Attribute("formatCode") ?? NumberFormat.BuiltIn(id);
        return NumberFormat.IsDate(code);
    }

    private bool Protected(Part part, XElement? cell) =>
        (string?)part.Root.Element(S + "sheetProtection")?.Attribute("sheet") is "1" or "true"
        && (string?)StyleOf(cell)?.Element(S + "protection")?.Attribute("locked") is not ("0" or "false");

    private bool IsTableHeading(Part part, int row, int column) =>
        part.Root.Element(S + "tableParts") is not null && _package.Relationships(part.Path).Values
            .Where(r => r.Type.EndsWith("/table", StringComparison.Ordinal)).Select(r => _package.Xml(r.Target))
            .Any(t => t is not null && (int?)t.Attribute("headerRowCount") is not 0 && ((string?)t.Attribute("ref"))?.Split(':') is [var a, _] && XlsxReader.RowOf(a) - 1 == row && Inside((string?)t.Attribute("ref"), row, column));

    private static bool Inside(string? area, int row, int column)
    {
        var ends = (area ?? "").Split(':');
        return area is not null && row + 1 >= XlsxReader.RowOf(ends[0]) && row + 1 <= XlsxReader.RowOf(ends[^1]) && column >= XlsxReader.Column(ends[0]) && column <= XlsxReader.Column(ends[^1]);
    }

    // Working out what depends on the changes

    private readonly Dictionary<(string, int), Node?> _parsed = [];

    private Node Parse(string formula, int sheet) => FormulaParser.Parse(formula, sheet, SheetByName, name => Named(name, sheet, 0));

    private int? SheetByName(string name) => _sheets.FindIndex(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is >= 0 and var i ? i : null;

    private Node? Named(string name, int sheet, int depth)
    {
        if (depth > 20)
            return null;
        var found = _workbook.Element(S + "definedNames")?.Elements(S + "definedName").Where(n => name.Equals((string?)n.Attribute("name"), StringComparison.OrdinalIgnoreCase)).ToList();
        // A name can belong to one sheet, counted among all sheets of the workbook. Those are left to Excel.
        return found is [var one] && one.Attribute("localSheetId") is null ? FormulaParser.Parse(one.Value, sheet, SheetByName, n => Named(n, sheet, depth + 1)) : null;
    }

    private Node? Tree(string formula, int sheet)
    {
        if (_parsed.TryGetValue((formula, sheet), out var tree))
            return tree;
        try
        {
            tree = Parse(formula, sheet);
        }
        catch (Exception ex) when (ex is UnknownFormulaException or FormatException)
        {
            tree = null;
        }
        return _parsed[(formula, sheet)] = tree;
    }

    private void Calculate()
    {
        for (var s = 0; s < _sheets.Count; s++)
            foreach (var ((row, column), cell) in _sheets[s].Cells.Where(c => c.Value.Element(S + "f") is not null).ToList())
            {
                var (state, value) = Resolve(s, row, column);
                if (state is State.Same)
                    continue;
                _sheets[s].Changed = true;
                Write(cell, state == State.New ? value : null);
                if (state == State.Unknown)
                    _unknown++;
            }
    }

    private object? ValueOf(int sheet, int row, int column) =>
        Resolve(sheet, row, column) is var (state, value) && state is State.Unknown or State.Visiting ? throw new UnknownFormulaException() : value;

    private (State State, object? Value) Resolve(int sheet, int row, int column)
    {
        var key = (sheet, row, column);
        if (!_sheets[sheet].Cells.TryGetValue((row, column), out var cell))
            return (State.Same, null);
        if (_results.TryGetValue(key, out var known) && !(known.State == State.New && known.Value is null))
            return known;
        var formula = FormulaOf(sheet, row, column, cell);
        if (formula is null)
            return _results[key] = (known.State == State.New ? State.New : State.Same, Stored(cell));
        _results[key] = (State.Visiting, null);
        return _results[key] = Work(key, cell, formula);
    }

    private (State, object?) Work((int Sheet, int Row, int Column) key, XElement cell, string formula)
    {
        var tree = Tree(formula, key.Sheet);
        var spread = (string?)cell.Element(S + "f")?.Attribute("t") is "array" or "dataTable";
        var needed = _typed.Contains(key);
        if (tree is null || spread)
        {
            // What it depends on is found as far as it can be read: every reference in its text.
            needed |= tree is not null ? Depends(tree) : FormulaParser.References(formula, key.Sheet, SheetByName) is not { } areas || areas.Any(Touched);
            return needed ? (State.Unknown, null) : (State.Same, Stored(cell));
        }
        if (!needed && !Depends(tree))
            return (State.Same, Stored(cell));
        try
        {
            return (State.New, _calculator.Value(tree) ?? 0.0);
        }
        catch (UnknownFormulaException)
        {
            return (State.Unknown, null);
        }
    }

    private bool Depends(Node? node) => node switch
    {
        Reference r => Touched(r.Area),
        Negate n => Depends(n.Of),
        Percent p => Depends(p.Of),
        Operation o => Depends(o.Left) || Depends(o.Right),
        Call c => Calculator.Wanders(c.Name) || c.Arguments.Any(Depends),
        _ => false
    };

    private bool Touched(Area a)
    {
        var part = _sheets[a.Sheet];
        for (var r = a.Top; r <= a.Bottom && r < part.Rows; r++)
            for (var c = a.Left; c <= a.Right && c < part.Columns; c++)
                if (Resolve(a.Sheet, r, c).State != State.Same)
                    return true;
        return false;
    }

    // Writing the file

    private byte[] Save()
    {
        var parts = new Dictionary<string, XElement?>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in _sheets.Where(s => s.Changed))
            parts[s.Path] = s.Root;

        // The list of cells in order of calculation must match the formulas. Excel makes a new one when it is missing.
        if (_rels.Values.FirstOrDefault(r => r.Type.EndsWith("/calcChain", StringComparison.Ordinal)) is { } chain)
        {
            parts[chain.Target] = null;
            var path = $"{OfficePackage.Folder(_main)}_rels/{_main[OfficePackage.Folder(_main).Length..]}.rels";
            if (_package.Xml(path) is { } rels)
            {
                rels.Elements().Where(r => (string?)r.Attribute("Id") == chain.Id).Remove();
                parts[path] = rels;
            }
            if (_package.Xml("[Content_Types].xml") is { } types)
            {
                types.Elements(Types + "Override").Where(o => ((string?)o.Attribute("PartName"))?.TrimStart('/').Equals(chain.Target, StringComparison.OrdinalIgnoreCase) == true).Remove();
                parts["[Content_Types].xml"] = types;
            }
        }
        var calc = _workbook.Element(S + "calcPr");
        if (calc is null)
        {
            calc = new XElement(S + "calcPr");
            // The schema fixes the order of parts: after the sheets and names.
            (_workbook.Element(S + "definedNames") ?? _workbook.Element(S + "externalReferences") ?? _workbook.Element(S + "functionGroups") ?? _workbook.Element(S + "sheets"))!.AddAfterSelf(calc);
        }
        calc.SetAttributeValue("fullCalcOnLoad", "1");
        parts[_main] = _workbook;
        return OfficePackage.Replace(_file, parts);
    }
}
