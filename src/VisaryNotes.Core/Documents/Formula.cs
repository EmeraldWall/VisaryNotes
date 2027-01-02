using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace VisaryNotes.Core.Documents;

/// <summary>An area of cells on one sheet, rows and columns from 0. A single cell is an area of one.</summary>
internal readonly record struct Area(int Sheet, int Top, int Left, int Bottom, int Right)
{
    public bool IsCell => Top == Bottom && Left == Right;
    public int Rows => Bottom - Top + 1;
    public int Columns => Right - Left + 1;
}

/// <summary>An error a formula gives as its result, such as #DIV/0!.</summary>
internal sealed record CellError(string Code)
{
    public static readonly CellError Div = new("#DIV/0!"), Na = new("#N/A"), Value = new("#VALUE!"), Ref = new("#REF!"), Num = new("#NUM!");
}

/// <summary>Thrown for a formula this calculator does not know. Its old result must not be shown as if it were new.</summary>
internal sealed class UnknownFormulaException() : Exception("Unknown formula");

internal abstract record Node;
internal sealed record Constant(object Value) : Node;
internal sealed record Reference(Area Area) : Node;
internal sealed record Negate(Node Of) : Node;
internal sealed record Percent(Node Of) : Node;
internal sealed record Operation(string Sign, Node Left, Node Right) : Node;
/// <param name="Arguments">An argument left out is null.</param>
internal sealed record Call(string Name, IReadOnlyList<Node?> Arguments) : Node;

/// <summary>Reads the text of a formula, without its equals sign, as the file stores it: English names, commas and A1 references.</summary>
internal sealed partial class FormulaParser
{
    public const int MaxRow = 1_048_576, MaxColumn = 16_384;
    private readonly string _s;
    private readonly int _sheet;
    private readonly Func<string, int?> _sheetByName;
    private readonly Func<string, Node?> _name;
    private int _at;
    private int _depth;

    private FormulaParser(string s, int sheet, Func<string, int?> sheetByName, Func<string, Node?> name) =>
        (_s, _sheet, _sheetByName, _name) = (s, sheet, sheetByName, name);

    /// <exception cref="UnknownFormulaException">The formula uses something this calculator does not know.</exception>
    /// <exception cref="FormatException">It is not a formula at all, such as one with a bracket missing.</exception>
    public static Node Parse(string formula, int sheet, Func<string, int?> sheetByName, Func<string, Node?> name)
    {
        var p = new FormulaParser(formula, sheet, sheetByName, name);
        var node = p.Compare();
        p.Space();
        return p._at == p._s.Length ? node : throw new FormatException();
    }

    /// <summary>The same formula moved by some rows and columns, as when it is filled down. References with $ stay.</summary>
    public static string Move(string formula, int rows, int columns) => Movable().Replace(formula, m =>
    {
        if (!m.Groups["c"].Success)
            return m.Value;
        var (column, row) = (ColumnOf(m.Groups["c"].Value), int.Parse(m.Groups["r"].Value, CultureInfo.InvariantCulture));
        if (m.Groups["fixc"].Length == 0)
            column += columns;
        if (m.Groups["fixr"].Length == 0)
            row += rows;
        return row is < 1 or > MaxRow || column is < 0 or >= MaxColumn ? "#REF!"
            : m.Groups["fixc"].Value + Sheet.Letter(column) + m.Groups["fixr"].Value + row.ToString(CultureInfo.InvariantCulture);
    });

    /// <summary>The areas named in a formula that cannot be read as a whole, or null when one of them is not clear.</summary>
    public static IReadOnlyList<Area>? References(string formula, int sheet, Func<string, int?> sheetByName)
    {
        var areas = new List<Area>();
        // Without the text in quotes, which may look like anything.
        var p = new FormulaParser(Texts().Replace(formula, "\"\""), sheet, sheetByName, _ => null);
        while (p._at < p._s.Length)
        {
            var c = p._s[p._at];
            if (c is '[' or ']' or '\\' or '{')
                return null;
            if (!char.IsLetter(c) && c is not ('$' or '_' or '\''))
            {
                if (char.IsAsciiDigit(c) && WholeRows().Match(p._s, p._at).Success)
                    return null;
                // A number is passed over whole, so that the E in 1E5 is not taken for a column.
                p._at += Math.Max(1, Number().Match(p._s, p._at).Length);
                continue;
            }
            try
            {
                var from = p._at;
                if (Name().Match(p._s, p._at) is { Success: true } word && p._s.AsSpan(p._at + word.Length).TrimStart() is ['(', ..])
                {
                    if (Calculator.Wanders(word.Value.ToUpperInvariant()))
                        return null;
                    p._at += word.Length;
                    continue;
                }
                if (p.Word() is Reference r)
                    areas.Add(r.Area);
                if (p._at == from)
                    return null;
            }
            catch (Exception ex) when (ex is UnknownFormulaException or FormatException)
            {
                return null;
            }
        }
        return areas;
    }

    [GeneratedRegex("""(?<!')"(?:[^"]|"")*"(?!')""")]
    private static partial Regex Texts();

    // Text in quotes and names of sheets come first, so nothing inside them is taken for a reference.
    [GeneratedRegex("""
        "(?:[^"]|"")*"|'(?:[^']|'')*'|(?<![A-Za-z0-9_.$])(?<fixc>\$?)(?<c>[A-Za-z]{1,3})(?<fixr>\$?)(?<r>[0-9]{1,7})(?![A-Za-z0-9_.(!])
        """)]
    private static partial Regex Movable();

    /// <summary>"AB" is column 27, counted from 0.</summary>
    public static int ColumnOf(string letters) => letters.Aggregate(0, (n, ch) => n * 26 + (char.ToUpperInvariant(ch) - 'A' + 1)) - 1;

    // From the loosest to the tightest: comparison, joining, sums, products, powers, percent, sign.

    private Node Compare()
    {
        if (++_depth > 200)
            throw new UnknownFormulaException();
        var left = Join();
        while (Sign("<>", "<=", ">=", "=", "<", ">") is { } sign)
            left = new Operation(sign, left, Join());
        _depth--;
        return left;
    }

    private Node Join()
    {
        var left = Sum();
        while (Sign("&") is not null)
            left = new Operation("&", left, Sum());
        return left;
    }

    private Node Sum()
    {
        var left = Product();
        while (Sign("+", "-") is { } sign)
            left = new Operation(sign, left, Product());
        return left;
    }

    private Node Product()
    {
        var left = Power();
        while (Sign("*", "/") is { } sign)
            left = new Operation(sign, left, Power());
        return left;
    }

    private Node Power()
    {
        var left = Signed();
        while (Sign("^") is not null)
            left = new Operation("^", left, Signed());
        return left;
    }

    /// <summary>A minus in front binds tighter than a power in spreadsheets: -2^2 is 4.</summary>
    private Node Signed()
    {
        var minus = false;
        while (Sign("-", "+") is { } sign)
            minus ^= sign == "-";
        var node = Single();
        while (Sign("%") is not null)
            node = new Percent(node);
        return minus ? new Negate(node) : node;
    }

    private Node Single()
    {
        Space();
        if (_at >= _s.Length)
            throw new FormatException();
        var c = _s[_at];
        if (c == '(')
        {
            _at++;
            var inner = Compare();
            if (Sign(",") is not null)
                throw new UnknownFormulaException();
            Expect(')');
            return inner;
        }
        if (c == '"')
            return new Constant(Quoted('"'));
        if (c == '#')
        {
            var error = ErrorCode().Match(_s, _at);
            if (!error.Success)
                throw new FormatException();
            _at += error.Length;
            return new Constant(new CellError(error.Value));
        }
        if (c is '{' or '[' or '@')
            throw new UnknownFormulaException();
        if (char.IsAsciiDigit(c) || c == '.')
        {
            if (WholeRows().Match(_s, _at) is { Success: true } rows)
            {
                _at += rows.Length;
                var (a, b) = (RowOf(rows.Groups[1].Value), RowOf(rows.Groups[2].Value));
                return new Reference(new Area(_sheet, Math.Min(a, b), 0, Math.Max(a, b), MaxColumn - 1));
            }
            var number = Number().Match(_s, _at);
            if (!number.Success)
                throw new FormatException();
            _at += number.Length;
            return new Constant(double.Parse(number.Value, CultureInfo.InvariantCulture));
        }
        return Word();
    }

    private Node Word()
    {
        var sheet = _sheet;
        var named = false;
        if (_s[_at] == '\'')
        {
            var name = Quoted('\'');
            if (_at >= _s.Length || _s[_at++] != '!')
                throw new FormatException();
            (sheet, named) = (_sheetByName(name) ?? throw new UnknownFormulaException(), true);
        }
        else if (SheetName().Match(_s, _at) is { Success: true } plain)
        {
            _at += plain.Length;
            (sheet, named) = (_sheetByName(plain.Groups[1].Value) ?? throw new UnknownFormulaException(), true);
        }

        if (Cells().Match(_s, _at) is { Success: true } cells)
        {
            _at += cells.Length;
            var (top, left) = (RowOf(cells.Groups[2].Value), ColumnOf(cells.Groups[1].Value));
            var (bottom, right) = cells.Groups[3].Success ? (RowOf(cells.Groups[4].Value), ColumnOf(cells.Groups[3].Value)) : (top, left);
            if (Math.Min(top, bottom) < 0 || Math.Max(top, bottom) >= MaxRow || Math.Max(left, right) >= MaxColumn)
                throw new FormatException();
            return new Reference(new Area(sheet, Math.Min(top, bottom), Math.Min(left, right), Math.Max(top, bottom), Math.Max(left, right)));
        }
        if (WholeColumns().Match(_s, _at) is { Success: true } columns)
        {
            _at += columns.Length;
            var (a, b) = (ColumnOf(columns.Groups[1].Value), ColumnOf(columns.Groups[2].Value));
            return new Reference(new Area(sheet, 0, Math.Min(a, b), MaxRow - 1, Math.Max(a, b)));
        }
        if (named && _at < _s.Length && _s[_at] == '#')
            return Single();

        var word = Name().Match(_s, _at);
        if (!word.Success)
            throw new FormatException();
        _at += word.Length;
        Space();
        var text = word.Value.ToUpperInvariant();
        if (_at < _s.Length && _s[_at] == '(')
        {
            _at++;
            return new Call(text.StartsWith("_XLFN.", StringComparison.Ordinal) ? text[6..] : text, Arguments());
        }
        if (text is "TRUE" or "FALSE")
            return new Constant(text == "TRUE");
        return _name(word.Value) ?? throw new UnknownFormulaException();
    }

    private List<Node?> Arguments()
    {
        var list = new List<Node?>();
        Space();
        if (_at < _s.Length && _s[_at] == ')')
        {
            _at++;
            return list;
        }
        while (true)
        {
            Space();
            list.Add(_at < _s.Length && _s[_at] is ',' or ')' ? null : Compare());
            if (Sign(",") is not null)
                continue;
            Expect(')');
            return list;
        }
    }

    private static int RowOf(string digits) => int.Parse(digits, CultureInfo.InvariantCulture) - 1;

    private void Space()
    {
        while (_at < _s.Length && char.IsWhiteSpace(_s[_at]))
            _at++;
    }

    private void Expect(char c)
    {
        Space();
        if (_at >= _s.Length || _s[_at++] != c)
            throw new FormatException();
    }

    private string? Sign(params ReadOnlySpan<string> signs)
    {
        Space();
        foreach (var sign in signs)
            if (string.CompareOrdinal(_s, _at, sign, 0, sign.Length) == 0)
            {
                _at += sign.Length;
                return sign;
            }
        return null;
    }

    private string Quoted(char quote)
    {
        var sb = new StringBuilder();
        for (_at++; _at < _s.Length; _at++)
        {
            if (_s[_at] != quote)
                sb.Append(_s[_at]);
            else if (_at + 1 < _s.Length && _s[_at + 1] == quote)
                sb.Append(_s[_at++]);
            else
            {
                _at++;
                return sb.ToString();
            }
        }
        throw new FormatException();
    }

    [GeneratedRegex(@"\G(?:\d+\.?\d*|\.\d+)(?:[eE][+-]?\d+)?")]
    private static partial Regex Number();

    [GeneratedRegex(@"\G#(?:DIV/0!|N/A|VALUE!|REF!|NAME\?|NUM!|NULL!)")]
    private static partial Regex ErrorCode();

    [GeneratedRegex(@"\G\$?([A-Za-z]{1,3})\$?([0-9]{1,7})(?![A-Za-z0-9_.(])(?:\s*:\s*\$?([A-Za-z]{1,3})\$?([0-9]{1,7})(?![A-Za-z0-9_.(]))?")]
    private static partial Regex Cells();

    [GeneratedRegex(@"\G\$?([A-Za-z]{1,3}):\$?([A-Za-z]{1,3})(?![A-Za-z0-9_.(])")]
    private static partial Regex WholeColumns();

    [GeneratedRegex(@"\G\$?([0-9]{1,7}):\$?([0-9]{1,7})(?![A-Za-z0-9_.(])")]
    private static partial Regex WholeRows();

    [GeneratedRegex(@"\G([\p{L}_][\p{L}\p{M}\p{N}_.]*)!")]
    private static partial Regex SheetName();

    [GeneratedRegex(@"\G[\p{L}_\\][\p{L}\p{M}\p{N}_.\\]*")]
    private static partial Regex Name();
}
