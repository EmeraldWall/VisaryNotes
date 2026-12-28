using System.Text;
using static VisaryNotes.Core.Documents.LittleEndian;
using static VisaryNotes.Core.Localization.L;

namespace VisaryNotes.Core.Documents;

/// <summary>
/// Reads the text of older PowerPoint presentations (.ppt, PowerPoint 97 to 2003, [MS-PPT]): titles, body text and text
/// boxes, slide by slide. The layout and pictures of this format are not read.
/// </summary>
public static class PptReader
{
    private const int DocumentRecord = 1000, SlideRecord = 1006, TextHeader = 3999, TextChars = 4000, TextBytes = 4008, OutlineRef = 3998, SlideList = 4080, SlidePersist = 1011;

    private sealed record Piece(int Type, string Text);

    public static Document Read(Stream stream, string fileName)
    {
        var file = new CompoundFile(ReadLimits.ReadAll(stream));
        var data = file.Stream("PowerPoint Document") ?? throw new DocumentReadException(T("This file is damaged or was not downloaded completely."));
        var user = file.Stream("Current User") ?? [];
        if (U16(user, 12) != 0 && I32(user, 12) == unchecked((int)0xF3D1C4DF))
            throw new DocumentReadException(T("This file is password protected. Ask the sender for a copy without a password."));

        // The file keeps old versions of what was edited. The last edit says where the current parts are.
        var places = new Dictionary<int, int>();
        var documentId = 0;
        var seen = new HashSet<int>();
        for (var at = I32(user, 16); at > 0 && at + 36 <= data.Length && U16(data, at + 2) == 4085 && seen.Add(at); at = I32(data, at + 16))
        {
            if (documentId == 0)
                documentId = I32(data, at + 24);
            var directory = I32(data, at + 20);
            var end = Math.Min(data.Length, directory + 8 + I32(data, directory + 4));
            for (var p = directory + 8; p + 4 <= end;)
            {
                var head = I32(data, p);
                p += 4;
                for (var i = 0; i < (head >>> 20) && p + 4 <= end; i++, p += 4)
                    places.TryAdd((head & 0xFFFFF) + i, I32(data, p));
            }
        }

        var doc = new Document { Format = DocumentFormat.Slides, Title = Path.GetFileNameWithoutExtension(fileName), Page = new PageSetup(254, 190.5, 0, 0, 0, 0) };
        if (!places.TryGetValue(documentId, out var root) || U16(data, root + 2) != DocumentRecord)
            throw new DocumentReadException(T("This file is damaged or was not downloaded completely."));
        var list = Records(data, root + 8, I32(data, root + 4)).FirstOrDefault(r => r.Type == SlideList && r.Instance == 0);
        List<Piece>? outline = null;
        var slidePlace = 0;
        void Close()
        {
            if (outline is null)
                return;
            var slide = new Slide { Number = doc.Slides.Count + 1 };
            var pieces = new List<Piece>();
            if (slidePlace > 0 && slidePlace + 8 <= data.Length && U16(data, slidePlace + 2) == SlideRecord)
                Collect(data, slidePlace + 8, I32(data, slidePlace + 4), outline, pieces, 0);
            if (pieces.Count == 0)
                pieces = outline;
            AddTo(slide, pieces);
            doc.Slides.Add(slide);
        }
        foreach (var r in list is null ? [] : Records(data, list.Start, list.Length))
        {
            if (r.Type == SlidePersist)
            {
                Close();
                outline = [];
                slidePlace = places.GetValueOrDefault(I32(data, r.Start));
            }
            else
            {
                Take(data, r, outline ?? []);
            }
        }
        Close();
        if (doc.Slides.FirstOrDefault()?.Title is { Length: > 0 } title)
            doc.Title = title;
        doc.Warnings.Add(T("This older PowerPoint format shows its text only"));
        return doc;
    }

    private sealed record Record(int Type, int Instance, int Start, int Length);

    private static IEnumerable<Record> Records(byte[] d, int at, int length)
    {
        var end = (int)Math.Min(d.Length, (long)at + Math.Max(0, length));
        while (at >= 0 && at + 8 <= end)
        {
            var size = I32(d, at + 4);
            if (size < 0 || at + 8L + size > d.Length)
                yield break;
            yield return new Record(U16(d, at + 2), U16(d, at) >> 4, at + 8, size);
            at += 8 + size;
        }
    }

    private static void Take(byte[] d, Record r, List<Piece> to)
    {
        switch (r.Type)
        {
            case TextHeader:
                to.Add(new Piece(I32(d, r.Start), ""));
                break;
            case TextChars or TextBytes when to.Count > 0:
                to[^1] = to[^1] with { Text = (r.Type == TextChars ? Encoding.Unicode : Encoding.Latin1).GetString(d, r.Start, r.Length) };
                break;
        }
    }

    /// <summary>The text boxes of a slide in the order they are drawn. Title and body text point into the outline.</summary>
    private static void Collect(byte[] d, int start, int length, List<Piece> outline, List<Piece> to, int depth)
    {
        if (depth > 24)
            return;
        foreach (var r in Records(d, start, length))
        {
            if (r.Type == OutlineRef)
            {
                if (I32(d, r.Start) is var i && i >= 0 && i < outline.Count)
                    to.Add(outline[i]);
            }
            else if (r.Type is TextHeader or TextChars or TextBytes)
                Take(d, r, to);
            else if (r.Length > 0 && (U16(d, r.Start - 8) & 0xF) == 0xF)
                Collect(d, r.Start, r.Length, outline, to, depth + 1);
        }
    }

    private static void AddTo(Slide slide, List<Piece> pieces)
    {
        var y = 0.0;
        foreach (var piece in pieces)
        {
            var lines = piece.Text.Split('\r').Select(l => l.Replace('\v', '\n').Trim()).Where(l => l.Length > 0 && l != "*").ToList();
            if (lines.Count == 0)
                continue;
            var isTitle = piece.Type is 0 or 6 && !slide.Shapes.Any(s => s.IsTitle);
            var shape = new SlideShape { IsTitle = isTitle, IsContent = true, X = 5, Width = 90, Y = isTitle ? 0 : y += 10, Height = 9 };
            foreach (var line in lines)
            {
                var p = new SlideParagraph { Bullet = !isTitle && piece.Type is 1 or 5 or 7 or 8 && lines.Count > 1 ? "\u2022" : null };
                p.Runs.Add(new Run(line, TextStyle.Plain));
                shape.Text.Add(p);
            }
            if (isTitle)
                slide.Title = lines[0].ReplaceLineEndings(" ");
            slide.Shapes.Add(shape);
        }
    }
}
