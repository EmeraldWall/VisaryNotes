using System.Xml.Linq;
using static VisaryNotes.Core.Localization.L;

namespace VisaryNotes.Core.Documents;

/// <summary>
/// Changes the text of a Word document (.docx). Only the letters that differ are touched, so bold words, links and the
/// rest of a paragraph keep their look, and everything else in the file stays as it was.
/// </summary>
public static class DocxEditor
{
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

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
                case TextChange.Replace:
                    Replace(p, TextPlan.Clean(edit.Text));
                    foreach (var look in edit.Looks ?? [])
                        Look(p, look);
                    break;
                case TextChange.AddBelow: p.AddAfterSelf(Like(p, TextPlan.Clean(edit.Text))); break;
                case TextChange.Delete: Delete(p); break;
            }
        }
        return OfficePackage.Replace(file, new Dictionary<string, XElement?> { [main] = root });
    }

    /// <summary>
    /// The pieces of a paragraph that the reader shows as its text, in order. This follows DocxReader.ReadInline, and a
    /// test holds the two together.
    /// </summary>
    private static IEnumerable<TextPiece> Pieces(XElement parent)
    {
        foreach (var el in parent.Elements())
        {
            if (el.Name == W + "r")
            {
                foreach (var c in el.Elements())
                    if (c.Name == W + "t")
                        yield return new TextPiece(c, c.Value, true);
                    else if (c.Name == W + "tab")
                        yield return new TextPiece(c, "\t", false);
                    else if ((c.Name == W + "br" || c.Name == W + "cr") && (string?)c.Attribute(W + "type") != "page")
                        yield return new TextPiece(c, "\n", false);
                    else if (c.Name == W + "noBreakHyphen")
                        yield return new TextPiece(c, "\u2011", false);
                    else if (DocxReader.Symbol(c) is { } symbol)
                        yield return new TextPiece(c, symbol, false);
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
        var pieces = Pieces(p).ToList();
        var plan = new TextPlan(pieces, text);
        foreach (var (piece, now) in plan.Changes)
            if (now.Length == 0)
                Remove(piece.Element);
            else
                piece.Element.ReplaceWith(Letters(now));
        if (plan.Placed || plan.Added.Length == 0)
            return;
        // No letters to hold on to: the change is next to a tab or a line break, or the paragraph was empty.
        var run = new XElement(W + "r");
        var before = plan.Before(pieces);
        var looks = before?.Parent?.Element(W + "rPr") ?? p.Descendants(W + "r").FirstOrDefault()?.Element(W + "rPr") ?? p.Element(W + "pPr")?.Element(W + "rPr");
        if (Looks(looks) is { } same)
            run.Add(same);
        run.Add(Letters(plan.Added));
        if (before is not null)
        {
            EndRunAfter(before);
            before.Parent!.AddAfterSelf(run);
        }
        else if (p.Elements(W + "r").FirstOrDefault() is { } first)
            first.AddBeforeSelf(run);
        else if (p.Element(W + "pPr") is { } properties)
            properties.AddAfterSelf(run);
        else
            p.AddFirst(run);
    }

    /// <summary>Moves what follows a piece in its run into a run of its own behind it.</summary>
    private static void EndRunAfter(XElement piece)
    {
        var rest = piece.ElementsAfterSelf().ToList();
        if (rest.Count == 0)
            return;
        var run = piece.Parent!;
        rest.ForEach(e => e.Remove());
        run.AddAfterSelf(new XElement(W + "r", run.Element(W + "rPr"), rest));
    }

    private static void Look(XElement p, LookChange change)
    {
        Cut(p, change.From);
        Cut(p, change.To);
        var at = 0;
        foreach (var piece in Pieces(p).ToList())
        {
            var from = at;
            at += piece.Text.Length;
            if (from < change.From || at > change.To)
                continue;
            var run = piece.Element.Parent!;
            if (run.Element(W + "rPr") is not { } looks)
                run.AddFirst(looks = new XElement(W + "rPr"));
            switch (change.Look)
            {
                // Hindi and Arabic letters have their own bold and italic.
                case LetterLook.Bold: Set(looks, "b", change.On ? null : "0"); Set(looks, "bCs", change.On ? null : "0"); break;
                case LetterLook.Italic: Set(looks, "i", change.On ? null : "0"); Set(looks, "iCs", change.On ? null : "0"); break;
                case LetterLook.Underline: Set(looks, "u", change.On ? "single" : "none"); break;
            }
        }
    }

    /// <summary>Makes a place in the text the end of a run.</summary>
    private static void Cut(XElement p, int place)
    {
        var at = 0;
        foreach (var piece in Pieces(p).ToList())
        {
            var to = at + piece.Text.Length;
            if (at < place && place < to)
            {
                var halves = Letters(piece.Text[..(place - at)]).Concat(Letters(piece.Text[(place - at)..])).ToList();
                piece.Element.ReplaceWith(halves);
                EndRunAfter(halves[0]);
                return;
            }
            if (to == place && piece.Text.Length > 0)
            {
                EndRunAfter(piece.Element);
                return;
            }
            at = to;
        }
    }

    /// <summary>The properties of a run in the order Word asks for.</summary>
    private static readonly string[] Order = ["rStyle", "rFonts", "b", "bCs", "i", "iCs", "caps", "smallCaps", "strike", "dstrike", "outline", "shadow", "emboss", "imprint",
        "noProof", "snapToGrid", "vanish", "webHidden", "color", "spacing", "w", "kern", "position", "sz", "szCs", "highlight", "u", "effect", "bdr", "shd", "fitText", "vertAlign",
        "rtl", "cs", "em", "lang", "eastAsianLayout", "specVanish", "oMath"];

    private static void Set(XElement looks, string name, string? value)
    {
        looks.Elements(W + name).Remove();
        var made = new XElement(W + name, value is null ? null : new XAttribute(W + "val", value));
        var place = Array.IndexOf(Order, name);
        if (looks.Elements().LastOrDefault(e => Array.IndexOf(Order, e.Name.LocalName) is var i && i >= 0 && i < place) is { } before)
            before.AddAfterSelf(made);
        else
            looks.AddFirst(made);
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
}
