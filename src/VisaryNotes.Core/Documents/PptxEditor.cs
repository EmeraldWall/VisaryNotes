using System.Xml.Linq;
using static VisaryNotes.Core.Localization.L;

namespace VisaryNotes.Core.Documents;

/// <summary>
/// Changes the text on the slides of a PowerPoint file (.pptx), the way <see cref="DocxEditor"/> does for Word: only
/// the letters that differ are touched, and everything else in the file stays as it was.
/// </summary>
public static class PptxEditor
{
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace P = "http://schemas.openxmlformats.org/presentationml/2006/main";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    /// <summary>More than the paragraphs of any slide, so that one number can say both the slide and the paragraph.</summary>
    private const int Room = 100_000;

    /// <summary>The place of a paragraph: its slide in the list of the file, hidden ones too, and its place among all on that slide.</summary>
    public static int Place(int slide, int paragraph) => slide * Room + paragraph;

    /// <summary>The slide of a place, as in <see cref="Slide.Place"/>.</summary>
    public static int SlideOf(int place) => place / Room;

    public static byte[] Apply(byte[] file, IReadOnlyList<TextEdit> edits)
    {
        using var package = new OfficePackage(file, "PowerPoint .pptx");
        var (main, root) = Main(package);
        if (root.Element(P + "modifyVerifier") is not null)
            throw new EditRefusedException(T("This presentation is protected against changes."));
        var changed = new Dictionary<string, XElement?>();
        foreach (var edit in edits)
        {
            if (SlidePart(package, main, root, SlideOf(edit.Paragraph)) is not { } path || (changed.GetValueOrDefault(path) ?? package.Xml(path)) is not { } slide
                || slide.Descendants(A + "p").ElementAtOrDefault(edit.Paragraph % Room) is not { } p)
                throw new EditRefusedException(T("This file cannot be changed here."));
            changed[path] = slide;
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
        return changed.Count == 0 ? file : OfficePackage.Replace(file, changed);
    }

    /// <summary>The text of a paragraph for the person to change.</summary>
    public static string TextOf(byte[] file, int paragraph)
    {
        using var package = new OfficePackage(file, "PowerPoint .pptx");
        var (main, root) = Main(package);
        var p = SlidePart(package, main, root, SlideOf(paragraph)) is { } path ? package.Xml(path)?.Descendants(A + "p").ElementAtOrDefault(paragraph % Room) : null;
        return p is null ? "" : string.Concat(Pieces(p).Select(x => x.Text));
    }

    private static (string Path, XElement Root) Main(OfficePackage package)
    {
        var main = package.MainPart("ppt/presentation.xml");
        return package.Xml(main) is { } root && root.Name == P + "presentation" ? (main, root) : throw new EditRefusedException(T("This file cannot be changed here."));
    }

    private static string? SlidePart(OfficePackage package, string main, XElement root, int slide) =>
        root.Element(P + "sldIdLst")?.Elements(P + "sldId").ElementAtOrDefault(slide) is { } id
        && package.Relationships(main).TryGetValue((string?)id.Attribute(R + "id") ?? "", out var rel) ? rel.Target : null;

    /// <summary>The pieces of a paragraph that the reader shows as its text. A field such as the date cannot be typed in, only removed.</summary>
    private static List<TextPiece> Pieces(XElement p) => p.Elements().Select(e =>
        e.Name == A + "r" ? new TextPiece(e, (string?)e.Element(A + "t") ?? "", true)
        : e.Name == A + "br" ? new TextPiece(e, "\n", false)
        : new TextPiece(e, e.Name == A + "fld" ? (string?)e.Element(A + "t") ?? "" : "", false)).Where(x => x.Text.Length > 0).ToList();

    private static void Replace(XElement p, string text)
    {
        var pieces = Pieces(p);
        var plan = new TextPlan(pieces, text);
        foreach (var (piece, now) in plan.Changes)
            if (now.Length == 0)
                piece.Element.Remove();
            else
                piece.Element.ReplaceWith(Letters(now, piece.Element.Element(A + "rPr")));
        if (plan.Placed || plan.Added.Length == 0)
            return;
        var before = plan.Before(pieces);
        var made = Letters(plan.Added, Plain(before?.Element(A + "rPr") ?? p.Elements(A + "r").FirstOrDefault()?.Element(A + "rPr") ?? p.Element(A + "endParaRPr")));
        if ((before ?? p.Element(A + "pPr")) is { } at)
            at.AddAfterSelf(made);
        else
            p.AddFirst(made);
    }

    /// <summary>A text as runs of one look, with a line break between its lines.</summary>
    private static List<XElement> Letters(string text, XElement? looks)
    {
        XElement? Looks() => looks is null ? null : new XElement(A + "rPr", looks.Attributes(), looks.Elements());
        var made = new List<XElement>();
        foreach (var line in text.Split('\n'))
        {
            made.Add(new XElement(A + "br", Looks()));
            if (line.Length > 0)
                made.Add(new XElement(A + "r", Looks(), new XElement(A + "t", line)));
        }
        // The first line has no break in front of it.
        made.RemoveAt(0);
        return made;
    }

    /// <summary>The look of a run without its link, which belongs to those words alone.</summary>
    private static XElement? Plain(XElement? looks)
    {
        if (looks is null)
            return null;
        var copy = new XElement(looks);
        copy.Elements().Where(e => e.Name.LocalName.StartsWith("hlink", StringComparison.Ordinal)).Remove();
        return copy;
    }

    private static void Look(XElement p, LookChange change)
    {
        Cut(p, change.From);
        Cut(p, change.To);
        var at = 0;
        foreach (var piece in Pieces(p))
        {
            var from = at;
            at += piece.Text.Length;
            if (from < change.From || at > change.To)
                continue;
            if (piece.Element.Element(A + "rPr") is not { } looks)
                piece.Element.AddFirst(looks = new XElement(A + "rPr"));
            if (change.Look == LetterLook.Underline)
                looks.SetAttributeValue("u", change.On ? "sng" : "none");
            else
                looks.SetAttributeValue(change.Look == LetterLook.Bold ? "b" : "i", change.On ? "1" : "0");
        }
    }

    /// <summary>Makes two runs of the one that a place falls into.</summary>
    private static void Cut(XElement p, int place)
    {
        var at = 0;
        foreach (var piece in Pieces(p))
        {
            if (at < place && place < at + piece.Text.Length && piece.IsText)
            {
                var rest = new XElement(piece.Element);
                rest.Element(A + "t")!.Value = piece.Text[(place - at)..];
                piece.Element.Element(A + "t")!.Value = piece.Text[..(place - at)];
                piece.Element.AddAfterSelf(rest);
                return;
            }
            at += piece.Text.Length;
        }
    }

    private static XElement Like(XElement p, string text) =>
        new(A + "p", p.Element(A + "pPr"), text.Length == 0 ? null : Letters(text, Plain(p.Elements(A + "r").LastOrDefault()?.Element(A + "rPr") ?? p.Element(A + "endParaRPr"))), p.Element(A + "endParaRPr"));

    private static void Delete(XElement p)
    {
        // A box or a table cell must have a paragraph, or PowerPoint calls the file damaged.
        if (p.Parent!.Elements(A + "p").Count() == 1)
            p.Elements().Where(e => e.Name != A + "pPr" && e.Name != A + "endParaRPr").Remove();
        else
            p.Remove();
    }
}
