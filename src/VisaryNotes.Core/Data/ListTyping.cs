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
}
