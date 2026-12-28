namespace VisaryNotes.Core.Data;

/// <summary>What a search result shows: the words it found, early enough in a short line to be seen.</summary>
public static class FoundWords
{
    private const int WordsBefore = 2;

    public static List<string> Terms(string query) => query
        .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(t => t.Replace("\"", ""))
        .Where(t => t.Length > 0)
        .ToList();

    /// <summary>The passage from a few words before the first match on.</summary>
    public static string Near(string passage, string query)
    {
        var words = passage.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var terms = Terms(query);
        var first = Array.FindIndex(words, w => terms.Any(t => Start(w, t) >= 0));
        return first <= WordsBefore ? string.Join(' ', words) : "\u2026" + string.Join(' ', words.Skip(first - WordsBefore));
    }

    /// <summary>A passage of a note without its reminder times and the signs that format it.</summary>
    public static string Plain(string passage) => string.Join(' ', NoteTasks.WithoutTimes(passage).Replace("**", "").Replace("[ ]", "")
        .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
        .Where(w => w is not ("-" or "*" or ">" or "[x]" or "[X]") && w.Trim('#').Length > 0));

    /// <summary>The line in pieces, each marked when it is a match. Joined together they are the line again.</summary>
    public static IReadOnlyList<(string Text, bool Found)> Pieces(string line, string query)
    {
        var terms = Terms(query);
        var pieces = new List<(string, bool)>();
        var from = 0;
        while (from < line.Length)
        {
            var next = terms.Select(t => (At: Start(line, t, from), t.Length)).Where(m => m.At >= 0)
                .OrderBy(m => m.At).ThenByDescending(m => m.Length).FirstOrDefault((At: -1, Length: 0));
            if (next.At < 0)
                break;
            if (next.At > from)
                pieces.Add((line[from..next.At], false));
            pieces.Add((line.Substring(next.At, next.Length), true));
            from = next.At + next.Length;
        }
        if (from < line.Length)
            pieces.Add((line[from..], false));
        return pieces;
    }

    /// <summary>Where a word starts with the term, as the search itself matches.</summary>
    private static int Start(string text, string term, int from = 0)
    {
        for (var at = from; (at = text.IndexOf(term, at, StringComparison.OrdinalIgnoreCase)) >= 0; at++)
            if (at == 0 || !char.IsLetterOrDigit(text[at - 1]))
                return at;
        return -1;
    }
}
