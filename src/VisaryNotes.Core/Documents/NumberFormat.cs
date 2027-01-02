using System.Collections.Concurrent;
using System.Globalization;
using System.Text;

namespace VisaryNotes.Core.Documents;

/// <summary>
/// Shows a spreadsheet number the way its format code says: "#,##0.00", "0%", "dd/mm/yyyy", "[$₹-4009] #,##0" and the
/// rest (ECMA-376 part 1, 18.8.30 and 18.8.31). Sections with conditions are followed, which is how lakh and crore
/// grouping is written. A code that cannot be understood falls back to the plain number.
/// </summary>
public static class NumberFormat
{
    public const string General = "General";
    private static readonly ConcurrentDictionary<string, Section[]> Cache = new();

    /// <summary>The formats known by number, which files do not spell out.</summary>
    public static string BuiltIn(int id) => id switch
    {
        1 => "0", 2 => "0.00", 3 => "#,##0", 4 => "#,##0.00",
        5 or 6 => "$#,##0;-$#,##0", 7 or 8 => "$#,##0.00;-$#,##0.00",
        9 => "0%", 10 => "0.00%", 11 => "0.00E+00", 12 => "# ?/?", 13 => "# ??/??",
        14 => "dd/mm/yyyy", 15 => "d-mmm-yy", 16 => "d-mmm", 17 => "mmm-yy",
        18 => "h:mm AM/PM", 19 => "h:mm:ss AM/PM", 20 => "h:mm", 21 => "h:mm:ss", 22 => "dd/mm/yyyy h:mm",
        37 or 38 => "#,##0;(#,##0)", 39 or 40 => "#,##0.00;(#,##0.00)",
        41 or 42 => "#,##0;-#,##0;\"-\"", 43 or 44 => "#,##0.00;-#,##0.00;\"-\"",
        45 => "mm:ss", 46 => "[h]:mm:ss", 47 => "mm:ss.0", 48 => "##0.0E+0", 49 => "@",
        >= 27 and <= 36 or >= 50 and <= 58 => "dd/mm/yyyy",
        _ => General
    };

    public static string Format(double value, string code, bool from1904 = false)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
            return "";
        if (string.IsNullOrEmpty(code) || code.Equals(General, StringComparison.OrdinalIgnoreCase))
            return Plain(value);
        try
        {
            var sections = Cache.GetOrAdd(code, Parse);
            var (section, signed) = Pick(sections, value);
            if (section is null)
                return Plain(value);
            var shown = signed ? value : Math.Abs(value);
            return (section.IsDate ? Date(section, value, from1904) : section.HasDigits ? Number(section, shown) : Literals(section, shown)).Trim();
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or OverflowException or IndexOutOfRangeException)
        {
            return Plain(value);
        }
    }

    /// <summary>True when a code shows a number as a date or a time.</summary>
    public static bool IsDate(string code) => code != General && Cache.GetOrAdd(code, Parse) is [var first, ..] && first.IsDate;

    /// <summary>The text of a cell that holds text, which a format may wrap in more text.</summary>
    public static string FormatText(string text, string code)
    {
        if (!code.Contains('@') || code == "@")
            return text;
        var section = Cache.GetOrAdd(code, Parse).FirstOrDefault(s => s.Parts.Any(p => p.Kind == Kind.Text));
        return section is null ? text : string.Concat(section.Parts.Select(p => p.Kind == Kind.Text ? text : p.Kind == Kind.Literal ? p.Value : ""));
    }

    /// <summary>Eleven figures at most, as a cell of ordinary width shows.</summary>
    public static string Plain(double value)
    {
        if (value == 0)
            return "0";
        var size = Math.Abs(value);
        if (size is >= 1e15 or < 1e-9)
            return value.ToString("0.#####E+00", CultureInfo.InvariantCulture);
        var decimals = Math.Clamp(10 - (int)Math.Floor(Math.Log10(Math.Max(1, size))), 0, 10);
        return Math.Round(value, decimals, MidpointRounding.AwayFromZero).ToString("0.##########", CultureInfo.InvariantCulture);
    }

    private enum Kind { Literal, Digit, Point, Comma, Percent, Exponent, Date, Text, General, Slash }

    private sealed record Part(Kind Kind, string Value);

    private sealed class Section
    {
        public List<Part> Parts { get; } = [];
        public string? Operator { get; set; }
        public double Limit { get; set; }
        public bool IsDate => Parts.Any(p => p.Kind == Kind.Date);
        public bool HasDigits => Parts.Any(p => p.Kind is Kind.Digit or Kind.General);
        public bool Matches(double v) => Operator switch { ">=" => v >= Limit, ">" => v > Limit, "<=" => v <= Limit, "<" => v < Limit, "=" => v == Limit, "<>" => v != Limit, _ => false };
    }

    /// <summary>The section for a value, and whether it still needs the value's own minus sign.</summary>
    private static (Section?, bool Signed) Pick(Section[] s, double value)
    {
        if (s.Length == 0)
            return (null, true);
        if (s.Any(x => x.Operator is not null))
        {
            foreach (var x in s.Take(2))
                if (x.Operator is not null && x.Matches(value))
                    return (x, !(value < 0 && x.Operator is "<" or "<="));
            var rest = s.Take(3).LastOrDefault(x => x.Operator is null) ?? s[Math.Min(s.Length, 3) - 1];
            return (rest, true);
        }
        if (value < 0 && s.Length > 1)
            return (s[1], false);
        if (value == 0 && s.Length > 2)
            return (s[2], false);
        return (s[0], true);
    }

    private static Section[] Parse(string code)
    {
        var sections = new List<Section>();
        var s = new Section();
        void Add(Kind k, string v)
        {
            if (k is Kind.Literal && s.Parts.Count > 0 && s.Parts[^1].Kind == Kind.Literal)
                s.Parts[^1] = new Part(k, s.Parts[^1].Value + v);
            else
                s.Parts.Add(new Part(k, v));
        }
        for (var i = 0; i < code.Length; i++)
        {
            var c = code[i];
            switch (c)
            {
                case ';':
                    sections.Add(s);
                    s = new Section();
                    break;
                case '"':
                    var end = code.IndexOf('"', i + 1);
                    if (end < 0) end = code.Length;
                    Add(Kind.Literal, code[(i + 1)..end]);
                    i = end;
                    break;
                case '\\' when i + 1 < code.Length:
                    Add(Kind.Literal, code[++i].ToString());
                    break;
                case '_' when i + 1 < code.Length:
                    i++;
                    Add(Kind.Literal, " ");
                    break;
                case '*' when i + 1 < code.Length:
                    i++;
                    break;
                case '[':
                    var close = code.IndexOf(']', i);
                    if (close < 0) throw new FormatException();
                    var inside = code[(i + 1)..close];
                    i = close;
                    if (inside.StartsWith('$'))
                        Add(Kind.Literal, inside[1..].Split('-')[0]);
                    else if (inside.Length > 0 && "<>=".Contains(inside[0]))
                    {
                        var op = inside.TakeWhile(ch => "<>=".Contains(ch)).Count();
                        s.Operator = inside[..op];
                        s.Limit = double.Parse(inside[op..], CultureInfo.InvariantCulture);
                    }
                    else if (inside.Length > 0 && inside.All(ch => char.ToLowerInvariant(ch) is 'h' or 'm' or 's'))
                        Add(Kind.Date, "[" + inside.ToLowerInvariant() + "]");
                    break;
                case '0' or '#' or '?':
                    Add(Kind.Digit, c.ToString());
                    break;
                case '.':
                    Add(Kind.Point, ".");
                    break;
                case ',':
                    Add(Kind.Comma, ",");
                    break;
                case '%':
                    Add(Kind.Percent, "%");
                    break;
                case '@':
                    Add(Kind.Text, "@");
                    break;
                case 'E' or 'e' when i + 1 < code.Length && code[i + 1] is '+' or '-':
                    Add(Kind.Exponent, code[++i].ToString());
                    break;
                case '/' when s.Parts.Any(p => p.Kind == Kind.Digit) && !s.IsDate:
                    Add(Kind.Slash, "/");
                    break;
                default:
                    if (code.AsSpan(i).StartsWith("AM/PM", StringComparison.OrdinalIgnoreCase))
                    {
                        Add(Kind.Date, "ampm");
                        i += 4;
                    }
                    else if (code.AsSpan(i).StartsWith("A/P", StringComparison.OrdinalIgnoreCase))
                    {
                        Add(Kind.Date, "ampm");
                        i += 2;
                    }
                    else if (code.AsSpan(i).StartsWith(General, StringComparison.OrdinalIgnoreCase))
                    {
                        Add(Kind.General, "");
                        i += General.Length - 1;
                    }
                    else if (char.ToLowerInvariant(c) is 'y' or 'm' or 'd' or 'h' or 's')
                    {
                        var run = 1;
                        while (i + run < code.Length && char.ToLowerInvariant(code[i + run]) == char.ToLowerInvariant(c)) run++;
                        Add(Kind.Date, new string(char.ToLowerInvariant(c), run));
                        i += run - 1;
                    }
                    else
                    {
                        Add(Kind.Literal, c.ToString());
                    }
                    break;
            }
        }
        sections.Add(s);
        return [.. sections];
    }

    private static string Literals(Section s, double value) =>
        s.Parts.Any(p => p.Kind == Kind.Text) ? Plain(value) : string.Concat(s.Parts.Where(p => p.Kind == Kind.Literal).Select(p => p.Value));

    private static string Number(Section s, double value)
    {
        var parts = s.Parts;
        if (parts.Any(p => p.Kind == Kind.General))
            return string.Concat(parts.Select(p => p.Kind == Kind.General ? Plain(value) : p.Kind is Kind.Literal ? p.Value : ""));
        if (parts.Any(p => p.Kind == Kind.Slash))
            return Fraction(value);
        value *= Math.Pow(100, parts.Count(p => p.Kind == Kind.Percent));

        var lastDigit = parts.FindLastIndex(p => p.Kind == Kind.Digit);
        var exponentAt = parts.FindIndex(p => p.Kind == Kind.Exponent);
        if (exponentAt >= 0)
            lastDigit = parts.FindLastIndex(exponentAt, p => p.Kind == Kind.Digit);
        // Commas after the last digit divide by a thousand each; a comma between digits asks for grouping.
        for (var i = lastDigit + 1; i < parts.Count && parts[i].Kind == Kind.Comma; i++)
            value /= 1000;
        var point = parts.FindIndex(p => p.Kind == Kind.Point);
        if (point > lastDigit && lastDigit >= 0 && parts.FindIndex(p => p.Kind == Kind.Digit) > point)
            point = -1;
        var firstDigit = parts.FindIndex(p => p.Kind == Kind.Digit);
        var wholeEnd = point >= 0 ? point : lastDigit + 1;
        var grouped = parts.Take(wholeEnd).Skip(Math.Max(0, firstDigit)).Any(p => p.Kind == Kind.Comma);
        var decimals = point < 0 ? 0 : parts.Skip(point).Take(lastDigit - point + 1).Count(p => p.Kind == Kind.Digit);

        var exponent = 0;
        if (exponentAt >= 0 && value != 0)
        {
            var wholeDigits = Math.Max(1, parts.Take(wholeEnd).Count(p => p.Kind == Kind.Digit));
            exponent = (int)Math.Floor(Math.Log10(Math.Abs(value)));
            exponent -= ((exponent % wholeDigits) + wholeDigits) % wholeDigits;
            value /= Math.Pow(10, exponent);
        }

        var rounded = Math.Abs(value) < 7.9e27
            ? Math.Round((decimal)Math.Abs(value), Math.Min(decimals, 28), MidpointRounding.AwayFromZero).ToString("F" + decimals, CultureInfo.InvariantCulture)
            : Math.Abs(value).ToString("F" + decimals, CultureInfo.InvariantCulture);
        var whole = rounded.Split('.')[0];
        var fraction = decimals > 0 ? rounded.Split('.')[1] : "";
        if (whole == "0")
            whole = "";

        // Whole digits are laid out from the right, so that text between the digits of the code keeps its place.
        var left = new StringBuilder();
        var next = whole.Length - 1;
        var placed = 0;
        void Digit(char d)
        {
            if (grouped && placed > 0 && placed % 3 == 0)
                left.Insert(0, ',');
            left.Insert(0, d);
            placed++;
        }
        for (var i = wholeEnd - 1; i >= 0; i--)
        {
            var p = parts[i];
            if (p.Kind == Kind.Digit)
            {
                if (next >= 0) Digit(whole[next--]);
                else if (p.Value == "0") Digit('0');
                else if (p.Value == "?") left.Insert(0, ' ');
                if (i == firstDigit)
                    while (next >= 0) Digit(whole[next--]);
            }
            else if (p.Kind == Kind.Literal && (i < firstDigit || next >= 0 || !p.Value.All(ch => ch is ',' or ' ')))
                left.Insert(0, p.Value);
            else if (p.Kind == Kind.Percent)
                left.Insert(0, '%');
        }
        if (firstDigit >= wholeEnd || firstDigit < 0)
            left.Append(whole);

        var right = new StringBuilder();
        if (point >= 0)
        {
            var at = 0;
            var keep = fraction.Length;
            var optional = parts.Skip(point).Take(lastDigit - point + 1).Where(p => p.Kind == Kind.Digit).Select(p => p.Value != "0").ToList();
            while (keep > 0 && optional[keep - 1] && fraction[keep - 1] == '0') keep--;
            if (keep > 0 || optional.Any(o => !o))
                right.Append('.');
            for (var i = point + 1; i <= lastDigit; i++)
            {
                if (parts[i].Kind == Kind.Digit)
                {
                    if (at < keep) right.Append(fraction[at]);
                    at++;
                }
                else if (parts[i].Kind == Kind.Literal)
                    right.Append(parts[i].Value);
            }
        }
        if (exponentAt >= 0)
        {
            var width = parts.Skip(exponentAt).Count(p => p.Kind == Kind.Digit);
            right.Append('E').Append(exponent < 0 ? "-" : parts[exponentAt].Value == "+" ? "+" : "").Append(Math.Abs(exponent).ToString("D" + Math.Max(1, width), CultureInfo.InvariantCulture));
            lastDigit = parts.FindLastIndex(p => p.Kind == Kind.Digit);
        }
        foreach (var p in parts.Skip(Math.Max(lastDigit + 1, wholeEnd)))
            if (p.Kind is Kind.Literal or Kind.Percent)
                right.Append(p.Value);

        var text = left.ToString() + right;
        var isZero = whole.Length == 0 && fraction.All(ch => ch == '0');
        return value < 0 && !isZero ? "-" + text.TrimStart() : text;
    }

    private static string Fraction(double value)
    {
        var whole = Math.Truncate(value);
        var rest = Math.Abs(value - whole);
        int top = 0, bottom = 1;
        for (var d = 1; d <= 99; d++)
        {
            var n = (int)Math.Round(rest * d);
            if (Math.Abs(rest - (double)n / d) < Math.Abs(rest - (double)top / bottom) - 1e-9)
                (top, bottom) = (n, d);
        }
        if (top == 0) return whole.ToString("0", CultureInfo.InvariantCulture);
        if (top == bottom) return (whole + Math.Sign(value)).ToString("0", CultureInfo.InvariantCulture);
        return (whole == 0 ? value < 0 ? "-" : "" : whole.ToString("0", CultureInfo.InvariantCulture) + " ") + $"{top}/{bottom}";
    }

    private static string Date(Section s, double value, bool from1904)
    {
        if (value < 0 || value > 2958465.99999)
            return Plain(value);
        // Fractions of a second are rounded first, so 10:29:59.9999 is shown as 10:30.
        var shown = s.Parts.Any(p => p.Kind == Kind.Digit) ? value : Math.Round(value * 86400) / 86400;
        var days = Math.Floor(shown);
        var time = TimeSpan.FromSeconds(Math.Round((shown - days) * 86400, 3));
        // Day 60 of 1900 never existed, but the first spreadsheets counted it.
        var date = (from1904 ? new DateTime(1904, 1, 1).AddDays(days) : new DateTime(1899, 12, 30).AddDays(days < 60 ? days + 1 : days)) + time;
        var twelve = s.Parts.Any(p => p.Value == "ampm");
        var c = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        var parts = s.Parts;
        for (var i = 0; i < parts.Count; i++)
        {
            var p = parts[i];
            if (p.Kind != Kind.Date)
            {
                if (p.Kind is Kind.Literal or Kind.Point or Kind.Comma or Kind.Slash) sb.Append(p.Kind == Kind.Point && !(i + 1 < parts.Count && parts[i + 1].Kind == Kind.Digit) ? "." : p.Value);
                else if (p.Kind == Kind.Digit) sb.Append((time.Milliseconds / 100).ToString(c));
                continue;
            }
            var hour = twelve ? (date.Hour + 11) % 12 + 1 : date.Hour;
            sb.Append(p.Value switch
            {
                "ampm" => date.Hour < 12 ? "AM" : "PM",
                "yy" or "y" => date.ToString("yy", c),
                ['y', ..] => date.ToString("yyyy", c),
                "d" => date.Day.ToString(c),
                "dd" => date.ToString("dd", c),
                "ddd" => date.ToString("ddd", c),
                ['d', ..] => date.ToString("dddd", c),
                "h" => hour.ToString(c),
                ['h', ..] => hour.ToString("00", c),
                "s" => date.Second.ToString(c),
                ['s', ..] => date.ToString("ss", c),
                ['[', 'h', ..] => Math.Floor(shown * 24 + 1e-9).ToString("0", c),
                ['[', 'm', ..] => Math.Floor(shown * 1440 + 1e-9).ToString("0", c),
                ['[', 's', ..] => Math.Floor(shown * 86400 + 1e-9).ToString("0", c),
                // m is minutes next to hours or seconds, months anywhere else.
                "m" or "mm" when IsMinutes(parts, i) => p.Value == "m" ? date.Minute.ToString(c) : date.ToString("mm", c),
                "m" => date.Month.ToString(c),
                "mm" => date.ToString("MM", c),
                "mmm" => date.ToString("MMM", c),
                "mmmmm" => date.ToString("MMM", c)[..1],
                _ => date.ToString("MMMM", c)
            });
        }
        return sb.ToString();
    }

    private static bool IsMinutes(List<Part> parts, int at)
    {
        for (var i = at - 1; i >= 0; i--)
            if (parts[i].Kind == Kind.Date && parts[i].Value != "ampm")
            {
                if (parts[i].Value.TrimStart('[')[0] == 'h') return true;
                break;
            }
        for (var i = at + 1; i < parts.Count; i++)
            if (parts[i].Kind == Kind.Date)
                return parts[i].Value.TrimStart('[')[0] == 's';
        return false;
    }
}
