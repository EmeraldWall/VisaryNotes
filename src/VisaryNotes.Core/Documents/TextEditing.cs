using System.Xml.Linq;

namespace VisaryNotes.Core.Documents;

public enum TextChange
{
    /// <summary>The paragraph gets a new text.</summary>
    Replace,
    /// <summary>A new paragraph that looks like this one goes below it.</summary>
    AddBelow,
    Delete
}

[Flags]
public enum LetterLook : byte
{
    None = 0,
    Bold = 1,
    Italic = 2,
    Underline = 4
}

/// <summary>A look switched on or off for the letters from one place in a paragraph to another.</summary>
public sealed record LookChange(int From, int To, LetterLook Look, bool On);

/// <param name="Paragraph">The place of the paragraph in the file, as in <see cref="Paragraph.Source"/>, when the change is made.</param>
/// <param name="Looks">What to make bold, italic or underlined, or not any more, in the text as it is after the change.</param>
public sealed record TextEdit(TextChange Change, int Paragraph, string Text = "", IReadOnlyList<LookChange>? Looks = null);

/// <summary>A piece of a paragraph's text: a stretch of letters, or one thing such as a line break that cannot be cut.</summary>
internal readonly record struct TextPiece(XElement Element, string Text, bool IsText);

/// <summary>Which pieces of a paragraph have to change for it to get a new text, so that all the others stay as they are.</summary>
internal sealed class TextPlan
{
    /// <summary>The first letter that differs.</summary>
    public int Start { get; }
    /// <summary>The letters that are new.</summary>
    public string Added { get; }
    /// <summary>False when no piece of letters could take the new ones: they are next to a break, or the paragraph was empty.</summary>
    public bool Placed { get; }
    /// <summary>The pieces that change with their new text, empty for one that goes.</summary>
    public List<(TextPiece Piece, string Now)> Changes { get; } = [];

    public TextPlan(IReadOnlyList<TextPiece> pieces, string text)
    {
        var old = string.Concat(pieces.Select(x => x.Text));
        var start = 0;
        while (start < old.Length && start < text.Length && old[start] == text[start])
            start++;
        var end = 0;
        while (end < old.Length - start && end < text.Length - start && old[^(end + 1)] == text[^(end + 1)])
            end++;
        // Letters with marks, emoji and Hindi syllables are made of several characters that must not end up in two places.
        if (start > 0 && start < old.Length && char.IsLowSurrogate(old[start]))
            start--;
        if (end > 0 && char.IsLowSurrogate(old[^end]))
            end--;
        (Start, Added) = (start, text[start..(text.Length - end)]);
        var stop = old.Length - end;

        // New letters belong to the piece in front of them, as when typing. At the start there is none, so the first one takes them.
        // When all of a piece is replaced, such as a bold name, the new text goes in its place and looks the same.
        var target = -1;
        var at = 0;
        for (var i = 0; i < pieces.Count; i++)
        {
            var to = at + pieces[i].Text.Length;
            if (pieces[i].IsText && (stop > start ? at <= start && start < to : at < start && start <= to || start == 0 && target < 0))
                target = i;
            at = to;
        }
        Placed = target >= 0;
        at = 0;
        for (var i = 0; i < pieces.Count; i++)
        {
            var (from, to) = (at, at + pieces[i].Text.Length);
            at = to;
            var (cutFrom, cutTo) = (Math.Max(from, start) - from, Math.Min(to, stop) - from);
            var cut = cutTo > cutFrom;
            var t = pieces[i].Text;
            if (!pieces[i].IsText)
            {
                if (cut)
                    Changes.Add((pieces[i], ""));
            }
            else if (cut)
                Changes.Add((pieces[i], t[..cutFrom] + (i == target ? Added : "") + t[cutTo..]));
            else if (i == target)
                Changes.Add((pieces[i], t[..(start - from)] + Added + t[(start - from)..]));
        }
    }

    /// <summary>The last piece in front of the change that is still there.</summary>
    public XElement? Before(IEnumerable<TextPiece> pieces)
    {
        var (before, passed) = (default(XElement), 0);
        foreach (var piece in pieces)
        {
            if (passed >= Start)
                break;
            passed += piece.Text.Length;
            before = piece.Element.Parent is null ? before : piece.Element;
        }
        return before;
    }

    /// <summary>Line ends as one character, and none of the control characters that XML does not allow.</summary>
    public static string Clean(string text) =>
        string.Concat(text.ReplaceLineEndings("\n").Where(c => c is '\t' or '\n' || !char.IsControl(c) && c is not ('\uFFFE' or '\uFFFF')));
}

/// <summary>Changes the text of a Word or PowerPoint file.</summary>
public static class TextEditor
{
    public static bool Knows(DocumentKind kind) => kind is DocumentKind.Docx or DocumentKind.Pptx;

    public static byte[] Apply(DocumentKind kind, byte[] file, IReadOnlyList<TextEdit> edits) => kind == DocumentKind.Pptx ? PptxEditor.Apply(file, edits) : DocxEditor.Apply(file, edits);

    public static string TextOf(DocumentKind kind, byte[] file, int paragraph) => kind == DocumentKind.Pptx ? PptxEditor.TextOf(file, paragraph) : DocxEditor.TextOf(file, paragraph);

    /// <summary>How each letter of a paragraph looks, with what its style and the design of its slide give it. Null when the letters cannot be told apart.</summary>
    /// <param name="length">The length of the paragraph's text in the file.</param>
    public static LetterLook[]? LooksOf(Document doc, int paragraph, int length)
    {
        if (RunsAt(doc, paragraph) is not { } runs)
            return length == 0 ? [] : null;
        // The numbers of footnotes are shown in the text but are not part of it.
        if (runs.Sum(r => r.Text.Length) != length)
            runs = runs.Where(r => !(r.Style.Superscript && r.Text.All(char.IsAsciiDigit))).ToList();
        return runs.Sum(r => r.Text.Length) != length ? null : runs.SelectMany(r => Enumerable.Repeat(
            (r.Style.Bold ? LetterLook.Bold : 0) | (r.Style.Italic ? LetterLook.Italic : 0) | (r.Style.Underline ? LetterLook.Underline : 0), r.Text.Length)).ToArray();
    }

    /// <summary>What to switch on and off so that letters that look one way look another.</summary>
    public static List<LookChange> Changes(IReadOnlyList<LetterLook> now, IReadOnlyList<LetterLook> wanted)
    {
        var changes = new List<LookChange>();
        var length = Math.Min(now.Count, wanted.Count);
        foreach (var look in new[] { LetterLook.Bold, LetterLook.Italic, LetterLook.Underline })
            for (var i = 0; i < length; i++)
            {
                if ((now[i] & look) == (wanted[i] & look))
                    continue;
                var (from, on) = (i, (wanted[i] & look) != 0);
                while (i < length && (now[i] & look) != (wanted[i] & look) && (wanted[i] & look) != 0 == on)
                    i++;
                changes.Add(new LookChange(from, i--, look, on));
            }
        return changes;
    }

    private static IReadOnlyList<Run>? RunsAt(Document doc, int place)
    {
        foreach (var shape in doc.Slides.SelectMany(s => s.Shapes))
        {
            if (shape.Text.FirstOrDefault(p => p.Source == place) is { } p)
                return p.Runs;
            if (shape.Table is { } table && Document.ParagraphAt([table], place) is Paragraph cell)
                return cell.Runs;
        }
        return Document.ParagraphAt(doc.Blocks, place) switch { Paragraph p => p.Runs, Heading h => h.Runs, _ => null };
    }
}
