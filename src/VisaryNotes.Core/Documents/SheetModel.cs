using System.Text;

namespace VisaryNotes.Core.Documents;

/// <summary>A cell as it is shown: its text after the number format, and the little formatting that carries meaning.</summary>
public sealed record SheetCell(string Text)
{
    public bool IsNumber { get; init; }
    public bool Bold { get; init; }
    public string? Fill { get; init; }
    public string? Color { get; init; }
    public int ColumnSpan { get; init; } = 1;
    public int RowSpan { get; init; } = 1;
}

/// <summary>A row by its number in the sheet (from 1), with its filled cells by column (from 0).</summary>
public sealed record SheetRow(int Number, SortedList<int, SheetCell> Cells);

public sealed class Sheet
{
    /// <summary>Rows looked at to find the row that names the columns.</summary>
    private const int HeaderSearch = 12;
    private int? _header;

    public required string Name { get; init; }
    public List<SheetRow> Rows { get; } = [];

    /// <summary>Widths in characters by column, where the file gives them.</summary>
    public Dictionary<int, double> Widths { get; } = [];
    public HashSet<int> HiddenColumns { get; } = [];
    public int FrozenRows { get; set; }
    public int FrozenColumns { get; set; }

    /// <summary>Set when the sheet holds more than is shown.</summary>
    public bool Cut { get; set; }

    /// <summary>The columns that have anything in them and are not hidden.</summary>
    public IReadOnlyList<int> Columns => _columns ??= Typing ? Enumerable.Range(0, Math.Min(CellBudget.MaxColumns, LastColumn + 2)).Where(c => !HiddenColumns.Contains(c)).ToList()
        : Rows.SelectMany(r => r.Cells.Keys).Distinct().Where(c => !HiddenColumns.Contains(c)).Order().ToList();
    private List<int>? _columns;

    private int LastColumn => Rows.SelectMany(r => r.Cells.Keys).DefaultIfEmpty(-1).Max();

    /// <summary>True while cells are being changed: empty ones show too, with room for more below and to the right.</summary>
    public bool Typing { get; private set; }

    /// <summary>Rows added below the last one, to type in.</summary>
    private const int FreeRows = 5;

    /// <summary>Makes room to type. The heading is settled first, so that empty rows do not change which one it is.</summary>
    public void OpenForTyping()
    {
        if (Typing || Cut)
            return;
        _ = Header;
        var heading = Header >= 0 ? Rows[Header] : null;
        // Short gaps between rows are filled. A hidden or far away row stays out of sight.
        for (var i = Rows.Count - 1; i > 0; i--)
            if (Rows[i].Number - Rows[i - 1].Number is > 1 and <= 4 && Tall.Count == 0)
                for (var n = Rows[i].Number - 1; n > Rows[i - 1].Number; n--)
                    if (!HiddenRows.Contains(n))
                        Rows.Insert(i, new SheetRow(n, []));
        var last = Rows.Count > 0 ? Rows[^1].Number : 0;
        for (var n = last + 1; n <= last + FreeRows; n++)
            if (!HiddenRows.Contains(n))
                Rows.Add(new SheetRow(n, []));
        _header = heading is null ? -1 : Rows.IndexOf(heading);
        _columns = null;
        Typing = true;
    }

    internal HashSet<int> HiddenRows { get; } = [];

    /// <summary>
    /// The place in <see cref="Rows"/> of the row that names the columns, or -1. It is the last frozen row when the
    /// file freezes one, else the first row near the top that is all words, nearly full, and has fuller rows below.
    /// </summary>
    public int Header => _header ??= FindHeader();

    private int FindHeader()
    {
        if (FrozenRows > 0)
        {
            var frozen = Rows.FindLastIndex(r => r.Number <= FrozenRows && r.Cells.Count > 1);
            if (frozen >= 0)
                return frozen;
        }
        var widest = Rows.Take(200).Select(r => r.Cells.Count).DefaultIfEmpty(0).Max();
        if (widest < 2)
            return -1;
        for (var i = 0; i < Math.Min(HeaderSearch, Rows.Count - 1); i++)
        {
            var cells = Rows[i].Cells.Values;
            if (cells.Count * 10 >= widest * 6 && cells.Count >= 2 && cells.All(c => !c.IsNumber && c.ColumnSpan == 1 && c.Text.Length is > 0 and < 80) && Rows[i + 1].Cells.Count >= 2)
                return i;
        }
        return -1;
    }

    /// <summary>Areas merged downwards, by place in <see cref="Rows"/> and column.</summary>
    internal List<(int From, int To, int Left, int Right)> Tall { get; } = [];

    /// <summary>One row as pairs of column name and value, for showing it by itself.</summary>
    public IReadOnlyList<(string Name, string Value)> Fields(int row) =>
        row < 0 || row >= Rows.Count ? [] : Rows[row].Cells.Where(c => c.Value.Text.Length > 0 && !HiddenColumns.Contains(c.Key)).Select(c => (ColumnName(c.Key), c.Value.Text)).ToList();

    /// <summary>What a column is called: its header, or its letter.</summary>
    public string ColumnName(int column) =>
        Header >= 0 && Rows[Header].Cells.TryGetValue(column, out var h) && h.Text.Length > 0 ? h.Text.ReplaceLineEndings(" ") : Letter(column);

    public static string Letter(int column)
    {
        var s = "";
        for (var c = column + 1; c > 0; c = (c - 1) / 26)
            s = (char)('A' + (c - 1) % 26) + s;
        return s;
    }

    internal void AppendPlainText(StringBuilder sb)
    {
        sb.AppendLine(Name);
        foreach (var r in Rows)
            sb.AppendLine(string.Join('\t', r.Cells.Values.Select(c => c.Text.ReplaceLineEndings(" "))));
        sb.AppendLine();
    }

    /// <summary>Applies merged areas and drops what is left empty at the end.</summary>
    internal void Finish(IEnumerable<(int Row, int Column, int RowSpan, int ColumnSpan)> merges)
    {
        var byNumber = new Dictionary<int, int>();
        for (var i = 0; i < Rows.Count; i++)
            byNumber[Rows[i].Number] = i;
        foreach (var (row, column, rowSpan, columnSpan) in merges)
        {
            if (!byNumber.TryGetValue(row, out var at) || !Rows[at].Cells.TryGetValue(column, out var cell))
                continue;
            // Rows that are not kept cannot be spanned.
            var rows = Rows.Skip(at).TakeWhile(r => r.Number < row + rowSpan).Count();
            Rows[at].Cells[column] = cell with { ColumnSpan = Math.Clamp(columnSpan, 1, 200), RowSpan = Math.Max(1, rows) };
            if (rows > 1)
                Tall.Add((at, at + rows - 1, column, column + Math.Clamp(columnSpan, 1, 200) - 1));
        }
        while (Rows.Count > 0 && Rows[^1].Cells.Values.All(c => c.Text.Length == 0))
            Rows.RemoveAt(Rows.Count - 1);
    }
}

/// <summary>Keeps a workbook within what a phone can hold.</summary>
internal sealed class CellBudget
{
    private int _left = 200_000;
    public const int MaxColumns = 256;
    public bool Take() => _left-- > 0;
    public bool Spent => _left <= 0;
}
