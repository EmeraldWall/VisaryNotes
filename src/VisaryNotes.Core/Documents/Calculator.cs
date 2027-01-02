using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace VisaryNotes.Core.Documents;

/// <summary>
/// Works out formulas the way spreadsheets do. It knows the functions found in mark lists, salary sheets and bills;
/// any other function throws an <see cref="UnknownFormulaException"/>, so a wrong number is never shown.
/// Values are double, string, bool, <see cref="CellError"/>, or null for an empty cell.
/// </summary>
/// <param name="cell">The value of a cell by sheet, row and column.</param>
/// <param name="used">How far a sheet is filled, so that a whole column is not read to its last row.</param>
internal sealed class Calculator(Func<int, int, int, object?> cell, Func<int, (int Rows, int Columns)> used)
{
    /// <summary>The functions whose cells cannot be told from the formula alone.</summary>
    public static bool Wanders(string function) => function is "INDIRECT" or "OFFSET";

    public object? Value(Node node) => node switch
    {
        Constant c => c.Value,
        Reference { Area.IsCell: true } r => cell(r.Area.Sheet, r.Area.Top, r.Area.Left),
        // One value from a whole area depends on where the formula stands, or spills into other cells.
        Reference => throw new UnknownFormulaException(),
        Negate n => Value(n.Of) is var v && v is CellError ? v : Arithmetic(v, x => -x),
        Percent p => Value(p.Of) is var v && v is CellError ? v : Arithmetic(v, x => x / 100),
        Operation o => Operate(o.Sign, Value(o.Left), Value(o.Right)),
        Call f => Function(f.Name, f.Arguments),
        _ => throw new UnknownFormulaException()
    };

    private static object Arithmetic(object? v, Func<double, double> with) => Number(v) is { } n ? with(n) : CellError.Value;

    private static object Operate(string sign, object? a, object? b)
    {
        if (a is CellError) return a;
        if (b is CellError) return b;
        switch (sign)
        {
            case "&":
                return Text(a) + Text(b);
            case "=" or "<>" or "<" or ">" or "<=" or ">=":
                var c = Order(a, b);
                return sign switch { "=" => c == 0, "<>" => c != 0, "<" => c < 0, ">" => c > 0, "<=" => c <= 0, _ => c >= 0 };
        }
        if (Number(a) is not { } x || Number(b) is not { } y)
            return CellError.Value;
        if (sign == "/" && y == 0)
            return CellError.Div;
        return Finite(sign switch { "+" => Close(x + y, x), "-" => Close(x - y, x), "*" => x * y, "/" => x / y, _ => Math.Pow(x, y) });
    }

    /// <summary>Spreadsheets call a sum zero when only the rounding error of its parts is left, as in 0.3 - 0.1 - 0.2.</summary>
    private static double Close(double result, double part) => Math.Abs(result) < Math.Abs(part) * 1e-15 ? 0 : result;

    private static object Finite(double d) => double.IsFinite(d) ? d : CellError.Num;

    /// <summary>Numbers come before text and text before TRUE and FALSE. Capitals make no difference.</summary>
    private static int Order(object? a, object? b)
    {
        a ??= b switch { string => "", bool => false, _ => 0.0 };
        b ??= a switch { string => "", bool => false, _ => 0.0 };
        static int Rank(object o) => o switch { double => 0, string => 1, _ => 2 };
        return (a, b) switch
        {
            (double x, double y) => Math.Abs(x - y) <= Math.Abs(x) * 1e-15 ? 0 : x.CompareTo(y),
            (string x, string y) => string.Compare(x, y, CultureInfo.InvariantCulture, CompareOptions.IgnoreCase),
            (bool x, bool y) => x.CompareTo(y),
            _ => Rank(a).CompareTo(Rank(b))
        };
    }

    private static double? Number(object? v) => v switch
    {
        null => 0,
        double d => d,
        bool b => b ? 1 : 0,
        string s when double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) => d,
        _ => null
    };

    private static string Text(object? v) => v switch
    {
        null => "",
        string s => s,
        bool b => b ? "TRUE" : "FALSE",
        double d => d.ToString("G15", CultureInfo.InvariantCulture),
        CellError e => e.Code,
        _ => ""
    };

    /// <summary>Ends a function early with an error, as an error in any argument does.</summary>
    private sealed class ErrorResult(CellError error) : Exception
    {
        public CellError Error { get; } = error;
    }

    private object? Function(string name, IReadOnlyList<Node?> a)
    {
        // These look at their arguments one by one, because an error in the part not chosen does not matter.
        switch (name)
        {
            case "IF" when a.Count is 2 or 3:
                var test = Single(a[0]);
                if (test is CellError) return test;
                if (Truth(test) is not { } yes) return CellError.Value;
                return yes ? a[1] is null ? 0.0 : Single(a[1]) : a.Count == 2 ? false : a[2] is null ? 0.0 : Single(a[2]);
            case "IFS" when a.Count % 2 == 0:
                for (var i = 0; i < a.Count; i += 2)
                {
                    var t = Single(a[i]);
                    if (t is CellError) return t;
                    if (Truth(t) == true) return Single(a[i + 1]);
                }
                return CellError.Na;
            case "IFERROR" when a.Count == 2:
                return Single(a[0]) is var first and not CellError ? first : Single(a[1]);
            case "IFNA" when a.Count == 2:
                return Single(a[0]) is var value && value is CellError { Code: "#N/A" } ? Single(a[1]) : value;
            case "ISERROR" when a.Count == 1:
                return Single(a[0]) is CellError;
            case "ISNA" when a.Count == 1:
                return Single(a[0]) is CellError { Code: "#N/A" };
            case "ISBLANK" when a.Count == 1:
                return a[0] is Reference { Area.IsCell: true } && Single(a[0]) is null;
            case "ISNUMBER" when a.Count == 1:
                return Single(a[0]) is double;
            case "ISTEXT" when a.Count == 1:
                return Single(a[0]) is string;
        }
        try
        {
            return Known(name, a);
        }
        catch (ErrorResult e)
        {
            return e.Error;
        }
    }

    private object? Known(string name, IReadOnlyList<Node?> a)
    {
        double N(int i, double missing = double.NaN)
        {
            var v = i < a.Count && a[i] is { } node ? Value(node) : double.IsNaN(missing) ? i < a.Count ? null : throw new UnknownFormulaException() : missing;
            return v is CellError e ? throw new ErrorResult(e) : Number(v) ?? throw new ErrorResult(CellError.Value);
        }
        string S(int i) => i < a.Count ? Value(a[i] ?? new Constant("")) is var v && v is CellError e ? throw new ErrorResult(e) : Text(v) : throw new UnknownFormulaException();
        object? V(int i) => i < a.Count ? a[i] is { } n ? Value(n) is var v && v is CellError e ? throw new ErrorResult(e) : v : null : throw new UnknownFormulaException();
        List<double> Numbers(int from = 0) => a.Skip(from).SelectMany(NumbersIn).ToList();

        switch (name)
        {
            case "SUM": return Finite(Total(Numbers()));
            case "AVERAGE": return Numbers() is { Count: > 0 } n1 ? Finite(Total(n1) / n1.Count) : CellError.Div;
            case "MIN": return Numbers().DefaultIfEmpty(0).Min();
            case "MAX": return Numbers().DefaultIfEmpty(0).Max();
            case "PRODUCT": return Numbers() is { Count: > 0 } n2 ? Finite(n2.Aggregate(1.0, (x, y) => x * y)) : 0.0;
            case "MEDIAN": return Numbers() is { Count: > 0 } n3 ? n3.Order().ToList() is var o ? (o[(o.Count - 1) / 2] + o[o.Count / 2]) / 2 : 0.0 : CellError.Num;
            case "STDEV" or "STDEV.S" or "STDEVP" or "STDEV.P" or "VAR" or "VAR.S" or "VARP" or "VAR.P":
                var list = Numbers();
                var all = name is "STDEVP" or "STDEV.P" or "VARP" or "VAR.P";
                if (list.Count < (all ? 1 : 2)) return CellError.Div;
                var mean = Total(list) / list.Count;
                var variance = list.Sum(x => (x - mean) * (x - mean)) / (all ? list.Count : list.Count - 1);
                return name[0] == 'S' ? Math.Sqrt(variance) : variance;
            case "LARGE" or "SMALL":
                var sorted = NumbersIn(a[0]).Order().ToList();
                var k = (int)Math.Ceiling(N(1));
                return k < 1 || k > sorted.Count ? CellError.Num : name == "SMALL" ? sorted[k - 1] : sorted[^k];
            case "RANK" or "RANK.EQ":
                var own = N(0);
                var others = NumbersIn(a[1]).ToList();
                return !others.Contains(own) ? CellError.Na : 1.0 + others.Count(x => N(2, 0) == 0 ? x > own : x < own);
            case "COUNT": return (double)a.Sum(CountNumbers);
            case "COUNTA": return (double)a.Sum(x => x is Reference r ? Filled(r.Area).Count() : 1);
            case "COUNTBLANK" when a is [Reference r0]:
                return (double)r0.Area.Rows * r0.Area.Columns - Filled(r0.Area).Count(v => v is not "");
            case "SUBTOTAL":
                // Numbers from 101 skip hidden rows, which are not known here.
                return N(0) switch
                {
                    1 => Known("AVERAGE", a.Skip(1).ToList()), 2 => Known("COUNT", a.Skip(1).ToList()), 3 => Known("COUNTA", a.Skip(1).ToList()),
                    4 => Known("MAX", a.Skip(1).ToList()), 5 => Known("MIN", a.Skip(1).ToList()), 9 => Known("SUM", a.Skip(1).ToList()),
                    _ => throw new UnknownFormulaException()
                };

            case "SUMIF" or "AVERAGEIF" when a.Count is 2 or 3 && a[0] is Reference range:
                return Matching([(range.Area, V(1))], a.ElementAtOrDefault(2) switch { null => range.Area, Reference r => r.Area with { Bottom = r.Area.Top + range.Area.Rows - 1, Right = r.Area.Left + range.Area.Columns - 1 }, _ => throw new UnknownFormulaException() }, name);
            case "COUNTIF" when a is [Reference range, _]:
                return Matching([(range.Area, V(1))], range.Area, name);
            case "SUMIFS" or "AVERAGEIFS" when a.Count >= 3 && a.Count % 2 == 1 && a[0] is Reference sum:
                return Matching(Pairs(a, 1, V), sum.Area, name);
            case "COUNTIFS" when a.Count >= 2 && a.Count % 2 == 0 && a[0] is Reference range:
                return Matching(Pairs(a, 0, V), range.Area, name);
            case "SUMPRODUCT" when a.All(x => x is Reference):
                var areas = a.Select(x => Clip(((Reference)x!).Area)).ToList();
                var sizes = a.Select(x => ((Reference)x!).Area).ToList();
                if (sizes.Any(x => x.Rows != sizes[0].Rows || x.Columns != sizes[0].Columns)) return CellError.Value;
                double products = 0;
                for (var r = 0; r < areas.Min(x => x.Rows); r++)
                    for (var c = 0; c < areas.Min(x => x.Columns); c++)
                        products += areas.Aggregate(1.0, (p, x) => p * (cell(x.Sheet, x.Top + r, x.Left + c) switch { double d => d, CellError e => throw new ErrorResult(e), _ => 0 }));
                return Finite(products);

            case "AND" or "OR" or "XOR":
                var truths = a.SelectMany(Values).Where(v => v is not (null or string)).Select(v => v is CellError e ? throw new ErrorResult(e) : Truth(v)!.Value).ToList();
                return truths.Count == 0 ? CellError.Value : name switch { "AND" => truths.All(t => t), "OR" => truths.Any(t => t), _ => truths.Count(t => t) % 2 == 1 };
            case "NOT": return Truth(V(0)) is { } truth ? !truth : CellError.Value;
            case "TRUE" when a.Count == 0: return true;
            case "FALSE" when a.Count == 0: return false;
            case "NA" when a.Count == 0: return CellError.Na;

            case "ROUND": return Round(N(0), N(1), x => Math.Round(x, MidpointRounding.AwayFromZero));
            case "ROUNDUP": return Round(N(0), N(1), x => x < 0 ? Math.Floor(x) : Math.Ceiling(x));
            case "ROUNDDOWN" or "TRUNC": return Round(N(0), N(1, 0), Math.Truncate);
            case "INT": return Math.Floor(N(0));
            case "ABS": return Math.Abs(N(0));
            case "SIGN": return (double)Math.Sign(N(0));
            case "SQRT": return N(0) is var q && q < 0 ? CellError.Num : Math.Sqrt(q);
            case "POWER": return Operate("^", N(0), N(1));
            case "EXP": return Finite(Math.Exp(N(0)));
            case "LN": return N(0) is var ln && ln <= 0 ? CellError.Num : Math.Log(ln);
            case "LOG10": return N(0) is var lt && lt <= 0 ? CellError.Num : Math.Log10(lt);
            case "PI" when a.Count == 0: return Math.PI;
            case "MOD": return N(1) is var by && by == 0 ? CellError.Div : N(0) - by * Math.Floor(N(0) / by);
            case "CEILING" or "FLOOR":
                var (amount, step) = (N(0), N(1));
                if (step == 0) return name == "CEILING" ? 0.0 : CellError.Div;
                if (amount > 0 && step < 0) return CellError.Num;
                var times = Math.Round(amount / step, 10);
                return (name == "CEILING" ? Math.Ceiling(times) : Math.Floor(times)) * step;

            case "CONCATENATE": return string.Concat(Enumerable.Range(0, a.Count).Select(S));
            case "CONCAT": return string.Concat(a.SelectMany(Values).Select(v => v is CellError e ? throw new ErrorResult(e) : Text(v)));
            case "LEFT": return S(0) is var l && N(1, 1) is var nl && nl < 0 ? CellError.Value : l[..(int)Math.Min(l.Length, nl)];
            case "RIGHT": return S(0) is var rt && N(1, 1) is var nr && nr < 0 ? CellError.Value : rt[^(int)Math.Min(rt.Length, nr)..];
            case "MID":
                var (text, start, length) = (S(0), (int)N(1), (int)N(2));
                return start < 1 || length < 0 ? CellError.Value : start > text.Length ? "" : text.Substring(start - 1, Math.Min(length, text.Length - start + 1));
            case "LEN": return (double)S(0).Length;
            case "TRIM": return string.Join(' ', S(0).Split(' ', StringSplitOptions.RemoveEmptyEntries));
            case "UPPER": return S(0).ToUpperInvariant();
            case "LOWER": return S(0).ToLowerInvariant();
            case "PROPER": return CultureInfo.InvariantCulture.TextInfo.ToTitleCase(S(0).ToLowerInvariant());
            case "REPT": return N(1) is var times2 && times2 is < 0 or > 32767 || S(0).Length * times2 > 32767 ? CellError.Value : string.Concat(Enumerable.Repeat(S(0), (int)N(1)));
            case "EXACT": return S(0) == S(1);
            case "SUBSTITUTE" when a.Count == 3: return S(1).Length == 0 ? S(0) : S(0).Replace(S(1), S(2), StringComparison.Ordinal);
            case "VALUE": return Number(V(0)) is { } parsed ? parsed : CellError.Value;
            case "TEXT": return V(0) is var shown && shown is string str ? str : NumberFormat.Format(Number(shown) ?? 0, S(1));

            case "DATE":
                var (y, m, d1) = ((int)N(0), (int)N(1), N(2));
                if (y is < 0 or > 9999) return CellError.Num;
                return new DateTime(y < 1900 ? y + 1900 : y, 1, 1).AddMonths(m - 1).AddDays(Math.Floor(d1) - 1).ToOADate();
            case "YEAR": return (double)Day(N(0)).Year;
            case "MONTH": return (double)Day(N(0)).Month;
            case "DAY": return (double)Day(N(0)).Day;
            case "WEEKDAY" when N(1, 1) is 1 or 2: return N(1, 1) == 1 ? (double)Day(N(0)).DayOfWeek + 1 : ((double)Day(N(0)).DayOfWeek + 6) % 7 + 1;
            case "DAYS": return Math.Floor(N(0)) - Math.Floor(N(1));
            case "EDATE": return Day(N(0)).AddMonths((int)N(1)).ToOADate();
            case "EOMONTH": return Day(N(0)) is var month ? new DateTime(month.Year, month.Month, 1).AddMonths((int)N(1) + 1).AddDays(-1).ToOADate() : 0.0;
            case "TODAY" when a.Count == 0: return DateTime.Today.ToOADate();
            case "NOW" when a.Count == 0: return DateTime.Now.ToOADate();
            case "PMT" when a.Count is 3 or 4 or 5:
                var (rate, periods, loan, future, early) = (N(0), N(1), N(2), N(3, 0), N(4, 0));
                if (periods == 0) return CellError.Num;
                if (rate == 0) return -(loan + future) / periods;
                var growth = Math.Pow(1 + rate, periods);
                return Finite(-rate * (loan * growth + future) / ((growth - 1) * (early != 0 ? 1 + rate : 1)));

            case "VLOOKUP" or "HLOOKUP" when a.Count is 3 or 4 && a[1] is Reference table:
                var upright = name == "VLOOKUP";
                var wanted = (int)N(2);
                var t = Clip(table.Area);
                if (wanted < 1) return CellError.Value;
                if (wanted > (upright ? table.Area.Columns : table.Area.Rows)) return CellError.Ref;
                var found = Position(V(0), upright ? t with { Right = t.Left } : t with { Bottom = t.Top }, Truth(a.Count == 4 ? V(3) ?? false : true) == true ? 1 : 0);
                return found < 0 ? CellError.Na : Got(upright ? cell(t.Sheet, t.Top + found, t.Left + wanted - 1) : cell(t.Sheet, t.Top + wanted - 1, t.Left + found));
            case "MATCH" when a.Count is 2 or 3 && a[1] is Reference { Area: var line } && (line.Rows == 1 || line.Columns == 1):
                return Position(V(0), Clip(line), Math.Sign(N(2, 1))) is var place && place < 0 ? CellError.Na : place + 1.0;
            case "INDEX" when a.Count is 2 or 3 && a[0] is Reference { Area: var from }:
                var (row, column) = ((int)N(1), (int)N(2, 0));
                if (a.Count == 2 && from.Rows == 1) (row, column) = (1, row);
                if (row == 0 && from.Rows == 1) row = 1;
                if (column == 0 && from.Columns == 1) column = 1;
                if (row < 0 || column < 0) return CellError.Value;
                if (row == 0 || column == 0) throw new UnknownFormulaException();
                return row > from.Rows || column > from.Columns ? CellError.Ref : Got(cell(from.Sheet, from.Top + row - 1, from.Left + column - 1));
            case "CHOOSE" when a.Count >= 2:
                return (int)N(0) is var pick && pick < 1 || pick >= a.Count ? CellError.Value : Single(a[pick]);
            case "ROWS" when a is [Reference h]: return (double)h.Area.Rows;
            case "COLUMNS" when a is [Reference w]: return (double)w.Area.Columns;
            default: throw new UnknownFormulaException();
        }
    }

    /// <summary>The value of an argument, where an empty cell stays null.</summary>
    private object? Single(Node? node) => node is null ? null : Value(node);

    private static object? Got(object? value) => value ?? 0.0;

    private static bool? Truth(object? v) => v switch
    {
        null => false,
        bool b => b,
        double d => d != 0,
        string s when bool.TryParse(s, out var b) => b,
        _ => null
    };

    private static object Round(double value, double digits, Func<double, double> how)
    {
        var scale = Math.Pow(10, Math.Clamp(Math.Truncate(digits), -300, 15));
        // 1.005 is stored as 1.00499999999999989: the last digit is settled before the half is looked for.
        var scaled = value * scale;
        var settled = Math.Abs(scaled) < 1e15 && scaled != 0 ? double.Parse(scaled.ToString("G15", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture) : scaled;
        return Finite(how(settled) / scale);
    }

    private static DateTime Day(double serial) => serial is >= 0 and < 2958466 ? DateTime.FromOADate(Math.Floor(serial) + (serial < 60 ? 1 : 0)) : throw new ErrorResult(CellError.Num);

    /// <summary>Adds up with a running correction, so that a long column of paise does not drift.</summary>
    private static double Total(List<double> numbers)
    {
        double sum = 0, lost = 0;
        foreach (var n in numbers)
        {
            var next = sum + n;
            lost += Math.Abs(sum) >= Math.Abs(n) ? sum - next + n : n - next + sum;
            sum = next;
        }
        return sum + lost;
    }

    private Area Clip(Area a)
    {
        var (rows, columns) = used(a.Sheet);
        return a with { Bottom = Math.Max(a.Top, Math.Min(a.Bottom, rows - 1)), Right = Math.Max(a.Left, Math.Min(a.Right, columns - 1)) };
    }

    private IEnumerable<object?> Cells(Area area)
    {
        var a = Clip(area);
        for (var r = a.Top; r <= a.Bottom; r++)
            for (var c = a.Left; c <= a.Right; c++)
                yield return cell(a.Sheet, r, c);
    }

    private IEnumerable<object> Filled(Area area) => Cells(area).OfType<object>();

    private IEnumerable<object?> Values(Node? node) => node is Reference r ? Cells(r.Area) : [Single(node)];

    /// <summary>In an area only real numbers count; an argument by itself may also be TRUE or a number in quotes.</summary>
    private IEnumerable<double> NumbersIn(Node? node)
    {
        if (node is Reference r)
        {
            foreach (var v in Cells(r.Area))
                if (v is double d) yield return d;
                else if (v is CellError e) throw new ErrorResult(e);
            yield break;
        }
        var single = Single(node);
        yield return single is CellError error ? throw new ErrorResult(error) : Number(single) ?? throw new ErrorResult(CellError.Value);
    }

    private int CountNumbers(Node? node) => node is Reference r ? Cells(r.Area).Count(v => v is double) : Single(node) is not CellError and var v && Number(v) is not null ? 1 : 0;

    private static List<(Area, object?)> Pairs(IReadOnlyList<Node?> a, int from, Func<int, object?> value)
    {
        var pairs = new List<(Area, object?)>();
        for (var i = from; i < a.Count; i += 2)
            pairs.Add((a[i] is Reference r ? r.Area : throw new UnknownFormulaException(), value(i + 1)));
        return pairs;
    }

    private object Matching(List<(Area Area, object? Wanted)> tests, Area of, string name)
    {
        if (tests.Any(t => t.Area.Rows != of.Rows || t.Area.Columns != of.Columns))
            return CellError.Value;
        var checks = tests.Select(t => (t.Area, Test: Test(t.Wanted))).ToList();
        // Empty cells past the end can only be counted, as in COUNTIF(A:A,""), which is left to a real spreadsheet.
        var (rows, columns) = tests.Select(t => t.Area).Append(of).Select(Clip).Aggregate((0, 0), (most, x) => (Math.Max(most.Item1, x.Rows), Math.Max(most.Item2, x.Columns)));
        (rows, columns) = (Math.Min(rows, of.Rows), Math.Min(columns, of.Columns));
        if (name.StartsWith("COUNT", StringComparison.Ordinal) && (rows < of.Rows || columns < of.Columns) && checks.All(c => c.Test(null)))
            throw new UnknownFormulaException();
        var (sum, count) = (new List<double>(), 0);
        for (var r = 0; r < rows; r++)
            for (var c = 0; c < columns; c++)
            {
                if (!checks.All(x => x.Test(cell(x.Area.Sheet, x.Area.Top + r, x.Area.Left + c))))
                    continue;
                count++;
                if (!name.StartsWith("COUNT", StringComparison.Ordinal))
                    switch (cell(of.Sheet, of.Top + r, of.Left + c))
                    {
                        case double d: sum.Add(d); break;
                        case CellError e: return e;
                    }
            }
        return name[0] switch { 'C' => (double)count, 'A' => sum.Count == 0 ? CellError.Div : Total(sum) / sum.Count, _ => Total(sum) };
    }

    /// <summary>A condition such as "&gt;=40", "Pass" or "A*".</summary>
    private static Func<object?, bool> Test(object? wanted)
    {
        if (wanted is not string s)
            return v => v is not null && v is not string && Order(v, wanted ?? 0.0) == 0;
        var sign = new[] { "<>", "<=", ">=", "=", "<", ">" }.FirstOrDefault(x => s.StartsWith(x, StringComparison.Ordinal)) ?? "";
        var rest = s[sign.Length..];
        object target = double.TryParse(rest, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : bool.TryParse(rest, out var b) ? b : rest;
        if (sign is "" or "=" or "<>")
        {
            Func<object?, bool> same;
            if (target is string text)
            {
                var pattern = new Regex("^" + Regex.Replace(Regex.Escape(text), @"~\\\*|~\\\?|\\\*|\\\?", m => m.Value switch { @"\*" => ".*", @"\?" => ".", _ => m.Value[1..] }) + "$", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
                same = v => text.Length == 0 ? v is null || sign == "" && v is "" : v is string x && pattern.IsMatch(x);
            }
            else
            {
                same = v => v is not null && Order(v is string x && Number(x) is { } n && target is double ? n : v, target) == 0;
            }
            return sign == "<>" ? v => !same(v) : same;
        }
        return v => v is not null and not CellError && (v is string) == (target is string) && (v is bool) == (target is bool)
            && Order(v, target) is var c && sign switch { "<" => c < 0, ">" => c > 0, "<=" => c <= 0, _ => c >= 0 };
    }

    /// <summary>Where a value is in a line of cells, from 0, or -1. Without an exact match asked for, the line is sorted and the last one not past it counts.</summary>
    private int Position(object? wanted, Area line, int kind)
    {
        wanted ??= 0.0;
        var at = -1;
        var i = 0;
        var test = kind == 0 && wanted is string s ? Test("=" + s) : null;
        foreach (var v in Cells(line))
        {
            if (v is not null and not CellError && (v is string) == (wanted is string) && (v is bool) == (wanted is bool))
            {
                var c = Order(v, wanted);
                if (kind == 0 && (test is not null ? test(v) : c == 0))
                    return i;
                if (kind > 0 && c <= 0 || kind < 0 && c >= 0)
                    at = i;
                else if (kind != 0)
                    break;
            }
            i++;
        }
        return at;
    }
}
