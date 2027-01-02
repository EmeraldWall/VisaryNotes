using System.Globalization;
using System.Text;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Tokens;
using UglyToad.PdfPig.Writer;
using static VisaryNotes.Core.Localization.L;

namespace VisaryNotes.Core.Documents;

/// <summary>
/// Something put on a page. Places are fractions of the page as it is seen, from its top left corner, so they mean the
/// same on the screen and in the file.
/// </summary>
/// <param name="Page">Counted from 1.</param>
/// <param name="Color">Such as 1A3E8C.</param>
public abstract record PdfMark(int Page, string Color);

/// <summary>Lines drawn by hand: a signature, a tick, or anything else.</summary>
/// <param name="Lines">Each line as x, y, x, y and so on.</param>
/// <param name="Width">How thick the lines are, as a fraction of the page's width.</param>
public sealed record PdfInk(int Page, string Color, IReadOnlyList<double[]> Lines, double Width) : PdfMark(Page, Color);

/// <summary>Typed words, one or more lines.</summary>
/// <param name="Size">The height of the letters as a fraction of the page's width, which does not change when the phone is turned.</param>
public sealed record PdfText(int Page, string Color, string Text, double X, double Y, double Size) : PdfMark(Page, Color)
{
    /// <summary>From the top of a line to the line its letters stand on, and from one line to the next, in letter heights.</summary>
    public const double Ascent = 0.93, LineHeight = 1.25;
}

/// <summary>A filled shape, used for words in a script that PDF's own letters do not cover: paths of M, L, C and Z in fractions of the page.</summary>
public sealed record PdfShape(int Page, string Color, IReadOnlyList<(char Move, double[] Points)> Path) : PdfMark(Page, Color);

/// <summary>
/// Writes signatures, ticks and words onto the pages of a PDF. They are added behind the end of the file, the way the
/// format provides for changes, so the document itself is kept bit for bit and everything in it goes on working.
/// </summary>
public static class PdfMarker
{
    /// <summary>How far a drawn curve's handles reach to make a smooth line through its points.</summary>
    private const double Smooth = 1.0 / 6;

    /// <exception cref="EditRefusedException">The file is protected or cannot be added to.</exception>
    public static byte[] Apply(byte[] file, IReadOnlyList<PdfMark> marks)
    {
        if (marks.Count == 0)
            return file;
        using var pdf = PdfOrganizer.Open(file);
        // Some files have a few bytes in front, and places in the file are then counted from the real start.
        var ending = Ending(file);
        var pages = Pages(pdf);
        if (ending is null || pages.Count != pdf.NumberOfPages)
            return Apply(PdfOrganizer.Rewrite(pdf), marks, again: true);
        return Add(file, pdf, pages, ending.Value, marks);
    }

    private static byte[] Apply(byte[] file, IReadOnlyList<PdfMark> marks, bool again)
    {
        using var pdf = PdfOrganizer.Open(file);
        return Ending(file) is { } ending && again ? Add(file, pdf, Pages(pdf), ending, marks) : throw new EditRefusedException(T("This file cannot be changed here."));
    }

    /// <summary>Where the newest list of objects is, and whether it is a stream. Null when the end of the file is damaged.</summary>
    private static (long At, bool Stream)? Ending(byte[] file)
    {
        if (!file.AsSpan().StartsWith("%PDF-"u8))
            return null;
        var tail = Encoding.Latin1.GetString(file, Math.Max(0, file.Length - 2048), Math.Min(2048, file.Length));
        var at = tail.LastIndexOf("startxref", StringComparison.Ordinal);
        if (at < 0 || !long.TryParse(string.Concat(tail[(at + 9)..].TrimStart().TakeWhile(char.IsAsciiDigit)), out var offset) || offset <= 0 || offset >= file.Length - 8)
            return null;
        var there = Encoding.Latin1.GetString(file, (int)offset, (int)Math.Min(24, file.Length - offset)).TrimStart();
        if (there.StartsWith("xref", StringComparison.Ordinal))
            return (offset, false);
        return there.Length > 0 && char.IsAsciiDigit(there[0]) && there.Contains("obj", StringComparison.Ordinal) ? (offset, true) : null;
    }

    private sealed record PageObject(IndirectReference Reference, DictionaryToken Dictionary, Dictionary<string, IToken> Inherited);

    /// <summary>The pages in order with what they take over from the groups they are in.</summary>
    private static List<PageObject> Pages(PdfDocument pdf)
    {
        var pages = new List<PageObject>();
        var seen = new HashSet<IndirectReference>();
        string[] passedOn = ["Resources", "MediaBox", "CropBox", "Rotate"];
        void Walk(IToken token, Dictionary<string, IToken> above, int depth)
        {
            if (token is not IndirectReferenceToken r || depth > 60 || !seen.Add(r.Data) || Resolve(pdf, r) is not DictionaryToken node)
                return;
            var own = new Dictionary<string, IToken>(above);
            foreach (var name in passedOn)
                if (node.Data.TryGetValue(name, out var value))
                    own[name] = value;
            if (node.Data.TryGetValue("Kids", out var kids) && Resolve(pdf, kids) is ArrayToken list)
                foreach (var kid in list.Data)
                    Walk(kid, own, depth + 1);
            else
                pages.Add(new PageObject(r.Data, node, own));
        }
        if (pdf.Structure.Catalog.CatalogDictionary.Data.TryGetValue("Pages", out var root))
            Walk(root, [], 0);
        return pages;
    }

    /// <summary>The part of a page that is seen, and how far it is turned to the right.</summary>
    private static (PdfRectangle Box, int Rotation) Seen(PdfDocument pdf, PageObject page)
    {
        PdfRectangle? Box(string name)
        {
            if (Resolve(pdf, page.Inherited.GetValueOrDefault(name)) is not ArrayToken { Length: 4 } a)
                return null;
            var v = a.Data.Select(t => Resolve(pdf, t) is NumericToken n ? n.Data : 0).ToArray();
            return new PdfRectangle(Math.Min(v[0], v[2]), Math.Min(v[1], v[3]), Math.Max(v[0], v[2]), Math.Max(v[1], v[3]));
        }
        var media = Box("MediaBox") ?? new PdfRectangle(0, 0, 612, 792);
        var box = media;
        if (Box("CropBox") is { } crop)
        {
            var (left, bottom, right, top) = (Math.Max(crop.Left, media.Left), Math.Max(crop.Bottom, media.Bottom), Math.Min(crop.Right, media.Right), Math.Min(crop.Top, media.Top));
            if (right > left && top > bottom)
                box = new PdfRectangle(left, bottom, right, top);
        }
        var turn = Resolve(pdf, page.Inherited.GetValueOrDefault("Rotate")) is NumericToken r ? r.Int : 0;
        return (box, (turn % 360 + 360) % 360);
    }

    private static IToken? Resolve(PdfDocument pdf, IToken? token)
    {
        for (var i = 0; i < 20 && token is IndirectReferenceToken r; i++)
            token = pdf.Structure.GetObject(r.Data)?.Data;
        return token;
    }

    private static byte[] Add(byte[] file, PdfDocument pdf, List<PageObject> pages, (long At, bool Stream) ending, IReadOnlyList<PdfMark> marks)
    {
        var table = pdf.Structure.CrossReferenceTable;
        long next = Math.Max(table.ObjectOffsets.Keys.Select(k => k.ObjectNumber).DefaultIfEmpty(0).Max() + 1, pdf.Structure.Trailer.Size);
        var output = new MemoryStream(file.Length + 65536);
        output.Write(file);
        if (file[^1] is not ((byte)'\n' or (byte)'\r'))
            output.WriteByte((byte)'\n');
        var places = new SortedDictionary<long, (long Offset, int Generation)>();

        void Object(long number, int generation, IToken value)
        {
            places[number] = (output.Position, generation);
            Say($"{number} {generation} obj\n");
            new TokenWriter().WriteToken(value, output);
            Say("\nendobj\n");
        }
        void Say(string s) => output.Write(Encoding.Latin1.GetBytes(s));
        IndirectReferenceToken Stream(byte[] data)
        {
            var packed = Pack(data);
            Object(next, 0, new StreamToken(Dictionary(("Length", new NumericToken(packed.Length)), ("Filter", NameToken.Create("FlateDecode"))), packed));
            return new IndirectReferenceToken(new IndirectReference(next++, 0));
        }

        IndirectReferenceToken? font = null, before = null;
        foreach (var group in marks.GroupBy(m => m.Page).Where(g => g.Key >= 1 && g.Key <= pages.Count))
        {
            var page = pages[group.Key - 1];
            var (box, rotation) = Seen(pdf, page);
            if (group.Any(m => m is PdfText) && font is null)
            {
                Object(next, 0, Dictionary(("Type", NameToken.Create("Font")), ("Subtype", NameToken.Create("Type1")), ("BaseFont", NameToken.Create("Helvetica")), ("Encoding", NameToken.Create("WinAnsiEncoding"))));
                font = new IndirectReferenceToken(new IndirectReference(next++, 0));
            }
            // What the page draws is put in brackets, so that whatever it changes does not reach what is added.
            before ??= Stream("q\n"u8.ToArray());
            var added = Stream(Encoding.Latin1.GetBytes(Draw(box, rotation, [.. group])));

            var page2 = new Dictionary<NameToken, IToken>();
            foreach (var (name, value) in page.Dictionary.Data)
                page2[NameToken.Create(name)] = value;
            var contents = new List<IToken> { before };
            switch (Resolve(pdf, page.Dictionary.Data.GetValueOrDefault("Contents")))
            {
                case ArrayToken list: contents.AddRange(list.Data); break;
                case StreamToken: contents.Add(page.Dictionary.Data["Contents"]); break;
            }
            contents.Add(added);
            page2[NameToken.Create("Contents")] = new ArrayToken(contents);
            if (font is not null)
            {
                var resources = Copy(Resolve(pdf, page.Inherited.GetValueOrDefault("Resources")));
                var fonts = Copy(Resolve(pdf, resources.FirstOrDefault(r => r.Key.Data == "Font").Value));
                fonts[NameToken.Create(FontName)] = font;
                resources[NameToken.Create("Font")] = new DictionaryToken(fonts);
                page2[NameToken.Create("Resources")] = new DictionaryToken(resources);
            }
            Object(page.Reference.ObjectNumber, page.Reference.Generation, new DictionaryToken(page2));
        }

        var trailer = new List<(string, IToken)> { ("Root", new IndirectReferenceToken(pdf.Structure.Trailer.Root)), ("Prev", new NumericToken(ending.At)) };
        if (pdf.Structure.Trailer.Info is IndirectReferenceToken info)
            trailer.Add(("Info", info));
        if (pdf.Structure.Trailer.Identifier is { Count: > 0 } id)
            trailer.Add(("ID", new ArrayToken(id.Cast<IToken>().ToList())));

        var start = output.Position;
        if (ending.Stream)
        {
            // A file whose lists are streams gets another stream, as some readers do not take the two mixed.
            places[next] = (start, 0);
            var rows = new MemoryStream();
            foreach (var (offset, generation) in places.Values)
                rows.Write([1, (byte)(offset >> 24), (byte)(offset >> 16), (byte)(offset >> 8), (byte)offset, (byte)(generation >> 8), (byte)generation]);
            var packed = Pack(rows.ToArray());
            trailer.AddRange([("Type", NameToken.Create("XRef")), ("Size", new NumericToken(next + 1)), ("W", new ArrayToken([new NumericToken(1), new NumericToken(4), new NumericToken(2)])),
                ("Index", new ArrayToken(Runs(places.Keys).SelectMany(r => new IToken[] { new NumericToken(r.From), new NumericToken(r.Count) }).ToList())),
                ("Length", new NumericToken(packed.Length)), ("Filter", NameToken.Create("FlateDecode"))]);
            Say($"{next} 0 obj\n");
            new TokenWriter().WriteToken(new StreamToken(Dictionary([.. trailer]), packed), output);
            Say("\nendobj\n");
        }
        else
        {
            Say("xref\n");
            foreach (var (from, count) in Runs(places.Keys))
            {
                Say($"{from} {count}\n");
                for (var n = from; n < from + count; n++)
                    Say(string.Create(CultureInfo.InvariantCulture, $"{places[n].Offset:0000000000} {places[n].Generation:00000} n \n"));
            }
            trailer.Add(("Size", new NumericToken(next)));
            Say("trailer\n");
            new TokenWriter().WriteToken(Dictionary([.. trailer]), output);
            Say("\n");
        }
        Say($"startxref\n{start}\n%%EOF\n");
        return output.ToArray();
    }

    private const string FontName = "VnHelv";

    private static DictionaryToken Dictionary(params (string Name, IToken Value)[] entries) => new(entries.ToDictionary(e => NameToken.Create(e.Name), e => e.Value));

    private static Dictionary<NameToken, IToken> Copy(IToken? dictionary) =>
        dictionary is DictionaryToken d ? d.Data.ToDictionary(e => NameToken.Create(e.Key), e => e.Value) : [];

    private static IEnumerable<(long From, int Count)> Runs(IEnumerable<long> numbers)
    {
        long from = 0;
        var count = 0;
        foreach (var n in numbers)
        {
            if (count > 0 && n == from + count)
            {
                count++;
                continue;
            }
            if (count > 0)
                yield return (from, count);
            (from, count) = (n, 1);
        }
        if (count > 0)
            yield return (from, count);
    }

    private static byte[] Pack(byte[] data)
    {
        var packed = new MemoryStream();
        using (var z = new System.IO.Compression.ZLibStream(packed, System.IO.Compression.CompressionLevel.Optimal, true))
            z.Write(data);
        return packed.ToArray();
    }

    /// <summary>The drawing commands for one page. They are written for the page as it is seen, with y going down.</summary>
    private static string Draw(PdfRectangle box, int rotation, IReadOnlyList<PdfMark> marks)
    {
        var (w, h) = rotation is 90 or 270 ? (box.Height, box.Width) : (box.Width, box.Height);
        var sb = new StringBuilder("\nQ\nq\n");
        sb.Append(rotation switch
        {
            90 => $"0 1 1 0 {N(box.Left)} {N(box.Bottom)}",
            180 => $"-1 0 0 1 {N(box.Right)} {N(box.Bottom)}",
            270 => $"0 -1 -1 0 {N(box.Right)} {N(box.Top)}",
            _ => $"1 0 0 -1 {N(box.Left)} {N(box.Top)}"
        }).Append(" cm\n1 J 1 j\n");
        foreach (var mark in marks)
        {
            var c = Convert.FromHexString(mark.Color.TrimStart('#'));
            var colour = $"{N(c[0] / 255.0)} {N(c[1] / 255.0)} {N(c[2] / 255.0)}";
            sb.Append(colour).Append(" rg ").Append(colour).Append(" RG\n");
            switch (mark)
            {
                case PdfInk ink:
                    sb.Append(N(ink.Width * w)).Append(" w\n");
                    foreach (var line in ink.Lines.Where(l => l.Length >= 2))
                        Curve(line.Select((v, i) => v * (i % 2 == 0 ? w : h)).ToArray(), sb);
                    break;
                case PdfText text:
                    var size = text.Size * w;
                    var y = text.Y * h + size * PdfText.Ascent;
                    sb.Append("BT /").Append(FontName).Append(' ').Append(N(size)).Append(" Tf\n");
                    foreach (var line in text.Text.ReplaceLineEndings("\n").Split('\n'))
                    {
                        sb.Append($"1 0 0 -1 {N(text.X * w)} {N(y)} Tm <").Append(Convert.ToHexString(WinAnsi(line)!)).Append("> Tj\n");
                        y += size * PdfText.LineHeight;
                    }
                    sb.Append("ET\n");
                    break;
                case PdfShape shape:
                    foreach (var (move, p) in shape.Path)
                        sb.AppendJoin(' ', p.Select((v, i) => N(v * (i % 2 == 0 ? w : h)))).Append(' ').Append(move switch { 'M' => "m", 'L' => "l", 'C' => "c", _ => "h" }).Append('\n');
                    sb.Append("f\n");
                    break;
            }
        }
        return sb.Append("Q\n").ToString();
    }

    /// <summary>A smooth line through all points, as the finger went.</summary>
    private static void Curve(double[] p, StringBuilder sb)
    {
        var n = p.Length / 2;
        double X(int i) => p[Math.Clamp(i, 0, n - 1) * 2];
        double Y(int i) => p[Math.Clamp(i, 0, n - 1) * 2 + 1];
        sb.Append($"{N(X(0))} {N(Y(0))} m\n");
        if (n == 1)
            sb.Append($"{N(X(0))} {N(Y(0))} l\n");
        for (var i = 0; i < n - 1; i++)
            sb.Append($"{N(X(i) + (X(i + 1) - X(i - 1)) * Smooth)} {N(Y(i) + (Y(i + 1) - Y(i - 1)) * Smooth)} {N(X(i + 1) - (X(i + 2) - X(i)) * Smooth)} {N(Y(i + 1) - (Y(i + 2) - Y(i)) * Smooth)} {N(X(i + 1))} {N(Y(i + 1))} c\n");
        sb.Append("S\n");
    }

    private static string N(double v) => (double.IsFinite(v) ? Math.Round(v, 3) : 0).ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>The characters 0x80 to 0x9F of the Windows alphabet, which every PDF reader has letters for.</summary>
    private const string Windows = "\u20AC\0\u201A\u0192\u201E\u2026\u2020\u2021\u02C6\u2030\u0160\u2039\u0152\0\u017D\0\0\u2018\u2019\u201C\u201D\u2022\u2013\u2014\u02DC\u2122\u0161\u203A\u0153\0\u017E\u0178";

    /// <summary>The text in PDF's own letters, or null when it has others, such as Hindi.</summary>
    private static byte[]? WinAnsi(string text)
    {
        var bytes = new byte[text.Length];
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            var at = c == 0 ? -1 : Windows.IndexOf(c);
            if (c is >= ' ' and < '\x7F' or >= '\u00A0' and <= '\u00FF') bytes[i] = (byte)c;
            else if (c == '\t') bytes[i] = (byte)' ';
            else if (at >= 0) bytes[i] = (byte)(0x80 + at);
            else return null;
        }
        return bytes;
    }

    /// <summary>True when a text can be written with PDF's own letters. Any other text is passed as a <see cref="PdfShape"/>.</summary>
    public static bool HasLetters(string text) => WinAnsi(text.ReplaceLineEndings("").Replace("\n", "")) is not null;
}
