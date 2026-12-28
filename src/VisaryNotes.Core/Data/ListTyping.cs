using System.Globalization;
using System.Text.RegularExpressions;

namespace VisaryNotes.Core.Data;

/// <summary>Carries a list on when Enter is pressed in it, as every writing app does.</summary>
public static partial class ListTyping
{
    [GeneratedRegex(@"^(\s*)(?:([-*+]) (\[[ xX]\] )?|(\d{1,4})([.)]) |(> ))(.*)$")]
    private static partial Regex Item();

    /// <param name="at">The place just after the new line.</param>
    /// <returns>The change to make next, or null when the line above is not a list item.</returns>
    public static TextChange? AfterNewLine(string text, int at)
    {
        if (at < 1 || at > text.Length || text[at - 1] != '\n')
            return null;
        var start = at >= 2 ? text.LastIndexOf('\n', at - 2) + 1 : 0;
        var m = Item().Match(text[start..(at - 1)].TrimEnd('\r'));
        if (!m.Success)
            return null;
        // Enter on an empty item ends the list: the marker goes and so does the extra line.
        if (m.Groups[7].Value.Trim().Length == 0)
            return new TextChange(start, text[start..at], "");
        var marker = m.Groups[2].Success ? $"{m.Groups[2].Value} {(m.Groups[3].Success ? "[ ] " : "")}"
            : m.Groups[4].Success ? (int.Parse(m.Groups[4].Value, CultureInfo.InvariantCulture) + 1).ToString(CultureInfo.InvariantCulture) + m.Groups[5].Value + " "
            : "> ";
        return new TextChange(at, "", m.Groups[1].Value + marker);
    }

    /// <summary>
    /// The first line a person writes in a new note is its title, so it becomes the note's heading. Null when the line is
    /// empty, long enough to be a sentence, or already something else, such as a list item.
    /// </summary>
    public static TextChange? TitleLine(string text)
    {
        var end = text.IndexOf('\n');
        var line = (end < 0 ? text : text[..end]).TrimEnd();
        return line.Length is 0 or > 100 || line[0] is '#' or '>' or '`' or '|' or ' ' or '[' or '!' || Item().IsMatch(line) ? null : new TextChange(0, "", "# ");
    }

    [GeneratedRegex(@"^(\s*)(#{1,6} |> |[-*+] \[[ xX]\] |[-*+] |\d{1,9}[.)] )?")]
    private static partial Regex Marker();

    /// <summary>
    /// Makes the selected lines a list, tasks, a heading or a quote. What a line already was gives way, and lines that
    /// all are this kind already go back to plain text.
    /// </summary>
    /// <returns>The change, and where the selection belongs after it.</returns>
    public static (TextChange Change, int Start, int Length) Mark(string text, int start, int length, string marker)
    {
        var from = start == 0 ? 0 : text.LastIndexOf('\n', start - 1) + 1;
        var last = length > 0 && text[start + length - 1] == '\n' ? start + length - 1 : start + length;
        var to = text.IndexOf('\n', last) is var end and >= 0 ? end : text.Length;
        var lines = text[from..to].Split('\n');
        var several = lines.Length > 1;
        bool Skipped(string line) => several && string.IsNullOrWhiteSpace(line);
        string Kind(string found) => found.Length > 1 && found[0] is '-' or '*' or '+' ? found.Contains('[') ? "- [ ] " : "- " : found;
        var remove = lines.All(l => Skipped(l) || Kind(Marker().Match(l).Groups[2].Value) == marker);
        var (first, changed) = (0, new string[lines.Length]);
        for (var i = 0; i < lines.Length; i++)
        {
            var m = Marker().Match(lines[i]);
            // A line that is this kind already keeps what it has, such as its tick.
            changed[i] = Skipped(lines[i]) || (!remove && Kind(m.Groups[2].Value) == marker)
                ? lines[i]
                : m.Groups[1].Value + (remove ? "" : marker) + lines[i][m.Length..];
            if (i == 0)
                first = changed[0].Length - lines[0].Length;
        }
        var result = string.Join('\n', changed);
        var newStart = Math.Max(from, start + first);
        var newEnd = Math.Max(newStart, start + length + result.Length - (to - from));
        return (new TextChange(from, text[from..to], result), newStart, length == 0 ? 0 : newEnd - newStart);
    }
}
