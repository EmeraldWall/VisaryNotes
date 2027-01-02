using System.Xml.Linq;
using static VisaryNotes.Core.Localization.L;

namespace VisaryNotes.Core.Documents;

public enum TextChange
{
    /// <summary>The paragraph gets a new text.</summary>
    Replace,
    /// <summary>A new paragraph that looks like this one goes below it.</summary>
    AddBelow,
    Delete
}

/// <param name="Paragraph">The place of the paragraph in the file, as in <see cref="Paragraph.Source"/>, when the change is made.</param>
public sealed record TextEdit(TextChange Change, int Paragraph, string Text = "");

/// <summary>
/// Changes the text of a Word document (.docx). Only the letters that differ are touched, so bold words, links and the
/// rest of a paragraph keep their look, and everything else in the file stays as it was.
/// </summary>
public static class DocxEditor
{
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

    /// <summary>A piece of a paragraph's text: a stretch of letters, or one thing such as a tab that cannot be cut.</summary>
    private readonly record struct Piece(XElement Element, string Text)
    {
        public bool IsText => Element.Name == W + "t";
    }

    public static byte[] Apply(byte[] file, IReadOnlyList<TextEdit> edits)
    {
        using var package = new OfficePackage(file, "Word .docx");
        var main = package.MainPart("word/document.xml");
        var root = package.Xml(main);
        if (root?.Element(W + "body") is not { } body)
            throw new EditRefusedException(T("This file cannot be changed here."));
        if (package.Xml(OfficePackage.Folder(main) + "settings.xml")?.Element(W + "documentProtection") is { } protection && (string?)protection.Attribute(W + "enforcement") is "1" or "true" or "on")
            throw new EditRefusedException(T("This document is protected against changes."));
        foreach (var edit in edits)
        {
            var p = body.Descendants(W + "p").ElementAtOrDefault(edit.Paragraph) ?? throw new EditRefusedException(T("This file cannot be changed here."));
            switch (edit.Change)
            {
                case TextChange.Replace: Replace(p, edit.Text); break;
                case TextChange.AddBelow: p.AddAfterSelf(Like(p, edit.Text)); break;
                case TextChange.Delete: Delete(p); break;
            }
        }
        return OfficePackage.Replace(file, new Dictionary<string, XElement?> { [main] = root });
    }

    /// <summary>
    /// The pieces of a paragraph that the reader shows as its text, in order. This follows DocxReader.ReadInline, and a
    /// test holds the two together.
    /// </summary>
    private static IEnumerable<Piece> Pieces(XElement parent)
    {
        foreach (var el in parent.Elements())
        {
            if (el.Name == W + "r")
            {
                foreach (var c in el.Elements())
                    if (c.Name == W + "t")
                        yield return new Piece(c, c.Value);
                    else if (c.Name == W + "tab")
                        yield return new Piece(c, "\t");
                    else if ((c.Name == W + "br" || c.Name == W + "cr") && (string?)c.Attribute(W + "type") != "page")
                        yield return new Piece(c, "\n");
                    else if (c.Name == W + "noBreakHyphen")
                        yield return new Piece(c, "\u2011");
                    else if (DocxReader.Symbol(c) is { } symbol)
                        yield return new Piece(c, symbol);
            }
            else if (el.Name == W + "sdt")
            {
                if (el.Element(W + "sdtContent") is { } content)
                    foreach (var piece in Pieces(content))
                        yield return piece;
            }
            else if (DocxReader.IsWrapper(el.Name))
            {
                foreach (var piece in Pieces(el))
                    yield return piece;
            }
        }
    }

    /// <summary>The text of a paragraph for the person to change. Footnote numbers are left out, as they are not typed.</summary>
    public static string TextOf(byte[] file, int paragraph)
    {
        using var package = new OfficePackage(file, "Word .docx");
        var p = package.Xml(package.MainPart("word/document.xml"))?.Element(W + "body")?.Descendants(W + "p").ElementAtOrDefault(paragraph);
        return p is null ? "" : string.Concat(Pieces(p).Select(x => x.Text));
    }

    private static void Replace(XElement p, string text)
    {
        text = Clean(text);
        var pieces = Pieces(p).ToList();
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
        var added = text[start..(text.Length - end)];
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
        at = 0;
        for (var i = 0; i < pieces.Count; i++)
        {
            var (from, to) = (at, at + pieces[i].Text.Length);
            at = to;
            var (cutFrom, cutTo) = (Math.Max(from, start) - from, Math.Min(to, stop) - from);
            var cut = cutTo > cutFrom;
            if (!pieces[i].IsText)
            {
                if (cut && i != target)
                    Remove(pieces[i].Element);
                continue;
            }
            var t = pieces[i].Text;
            if (cut)
                t = t[..cutFrom] + (i == target ? added : "") + t[cutTo..];
            else if (i == target)
                t = t[..(start - from)] + added + t[(start - from)..];
            else
                continue;
            Write(pieces[i].Element, t);
        }
        if (target >= 0 || added.Length == 0)
            return;
        // No letters to hold on to: the change is next to a tab or a line break, or the paragraph was empty.
        var run = new XElement(W + "r");
        var (before, passed) = (default(XElement), 0);
        foreach (var piece in pieces)
        {
            if (passed >= start)
                break;
            passed += piece.Text.Length;
            before = piece.Element.Parent is null ? before : piece.Element;
        }
        var looks = before?.Parent?.Element(W + "rPr") ?? p.Descendants(W + "r").FirstOrDefault()?.Element(W + "rPr") ?? p.Element(W + "pPr")?.Element(W + "rPr");
        if (Looks(looks) is { } same)
            run.Add(same);
        run.Add(Letters(added));
        if (before is not null)
        {
            // The rest of the run moves behind the new one.
            var rest = before.ElementsAfterSelf().ToList();
            var owner = before.Parent!;
            owner.AddAfterSelf(run);
            if (rest.Count > 0)
            {
                rest.ForEach(e => e.Remove());
                run.AddAfterSelf(new XElement(W + "r", owner.Element(W + "rPr") is { } r ? new XElement(r) : null, rest));
            }
        }
        else if (p.Elements(W + "r").FirstOrDefault() is { } first)
            first.AddBeforeSelf(run);
        else if (p.Element(W + "pPr") is { } properties)
            properties.AddAfterSelf(run);
        else
            p.AddFirst(run);
    }

    /// <summary>Puts a text in the place of a w:t, with its tabs and line breaks as Word writes them.</summary>
    private static void Write(XElement t, string text)
    {
        if (text.Length == 0)
            Remove(t);
        else
            t.ReplaceWith(Letters(text));
    }

    private static List<XElement> Letters(string text)
    {
        var list = new List<XElement>();
        var from = 0;
        for (var i = 0; i <= text.Length; i++)
        {
            if (i < text.Length && text[i] is not ('\t' or '\n'))
                continue;
            if (i > from)
                list.Add(new XElement(W + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), text[from..i]));
            if (i < text.Length)
                list.Add(new XElement(W + (text[i] == '\t' ? "tab" : "br")));
            from = i + 1;
        }
        return list;
    }

    private static void Remove(XElement piece)
    {
        var run = piece.Parent;
        piece.Remove();
        if (run is not null && run.Name == W + "r" && run.Elements().All(e => e.Name == W + "rPr"))
            run.Remove();
    }

    /// <summary>A new paragraph with the style, list and letters of another one, but without what belongs to that one only.</summary>
    private static XElement Like(XElement p, string text)
    {
        var made = new XElement(W + "p");
        if (p.Element(W + "pPr") is { } properties)
        {
            var copy = new XElement(properties);
            copy.Elements().Where(e => e.Name == W + "sectPr" || e.Name == W + "pPrChange").Remove();
            copy.Elements(W + "rPr").Elements().Where(e => e.Name == W + "ins" || e.Name == W + "del" || e.Name == W + "rPrChange").Remove();
            made.Add(copy);
        }
        text = Clean(text);
        if (text.Length > 0)
            made.Add(new XElement(W + "r", Looks(p.Descendants(W + "r").LastOrDefault(r => r.Elements(W + "t").Any())?.Element(W + "rPr")), Letters(text)));
        return made;
    }

    private static XElement? Looks(XElement? runProperties)
    {
        if (runProperties is null)
            return null;
        var copy = new XElement(runProperties);
        // A new word is not a footnote mark or a link, even when it follows one.
        copy.Elements().Where(e => e.Name == W + "rStyle" || e.Name == W + "vertAlign" || e.Name == W + "rPrChange" || e.Name == W + "ins" || e.Name == W + "del").Remove();
        return copy;
    }

    private static void Delete(XElement p)
    {
        // A table cell must end with a paragraph, and the last paragraph of a section holds its page size.
        var last = p.Parent!.Name == W + "tc" && !p.ElementsAfterSelf(W + "p").Any();
        if (last || p.Parent.Elements(W + "p").Count() == 1 || p.Element(W + "pPr")?.Element(W + "sectPr") is not null)
            p.Elements().Where(e => e.Name != W + "pPr").Remove();
        else
            p.Remove();
    }

    /// <summary>Line ends as one character, and none of the control characters that XML does not allow.</summary>
    private static string Clean(string text) =>
        string.Concat(text.ReplaceLineEndings("\n").Where(c => c is '\t' or '\n' || !char.IsControl(c) && c is not ('\uFFFE' or '\uFFFF')));
}
