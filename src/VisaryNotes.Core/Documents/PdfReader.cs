using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.DocumentLayoutAnalysis;
using UglyToad.PdfPig.DocumentLayoutAnalysis.PageSegmenter;
using UglyToad.PdfPig.DocumentLayoutAnalysis.ReadingOrderDetector;
using UglyToad.PdfPig.DocumentLayoutAnalysis.WordExtractor;
using static VisaryNotes.Core.Localization.L;

namespace VisaryNotes.Core.Documents;

/// <summary>
/// Reflows PDF pages with PdfPig (Apache 2.0) for Reading view: words are grouped into blocks (Docstrum), blocks are
/// put in reading order, larger text becomes headings and words split by a hyphen at a line end are joined again.
/// The reader asks <see cref="PdfSession"/> for one page at a time. <see cref="Read"/> reflows a whole file.
/// </summary>
public static class PdfReader
{
    private const double PointsToMm = 25.4 / 72;

    public static Document Read(Stream stream, string fileName)
    {
        using var pdf = PdfSession.Open(ReadLimits.ReadAll(stream), fileName);
        var doc = new Document { Format = DocumentFormat.Pdf, Title = pdf.Title, Author = pdf.Author };
        for (var n = 1; n <= pdf.Pages.Count; n++)
            doc.Blocks.AddRange(pdf.Blocks(n));
        if (!pdf.HasText)
            doc.Warnings.Add(ScanWarning);
        return doc;
    }

    public static string ScanWarning => T("This PDF is a scan, so it has pictures of pages and no text to select or search.");

    /// <summary>
    /// The letters of a page with the text they stand for. In Hindi and other scripts where letters join and change
    /// places, a PDF draws shapes that are not letters and keeps the real text beside them (ActualText). Reading the
    /// shapes alone gives words that look nearly right but cannot be searched or copied.
    /// </summary>
    internal static List<Letter> Letters(Page page)
    {
        var real = new Dictionary<Letter, Letter?>(ReferenceEqualityComparer.Instance);
        void Visit(MarkedContentElement span, int depth)
        {
            var letters = span.Letters;
            if (!string.IsNullOrEmpty(span.ActualText) && letters.Count > 0 && !span.ActualText.Trim().Contains(' ')
                && letters.All(l => Math.Abs(l.StartBaseLine.Y - letters[0].StartBaseLine.Y) < 0.5))
            {
                var (first, last) = (letters[0], letters[^1]);
                foreach (var l in letters)
                    real[l] = null;
                real[first] = new Letter(span.ActualText.Trim('\uFEFF'), first.BoundingBox, first.GlyphRectangleLoose, first.StartBaseLine, last.EndBaseLine, letters.Sum(l => l.Width), first.FontSize,
                    first.FontDetails, first.RenderingMode, first.StrokeColor, first.FillColor, first.PointSize, first.TextSequence);
                return;
            }
            if (depth < 64)
                foreach (var child in span.Children)
                    Visit(child, depth + 1);
        }
        foreach (var span in page.GetMarkedContents())
            Visit(span, 0);
        // A shape the file gives no text for comes out as a control character.
        return page.Letters.Select(l => real.TryGetValue(l, out var fixedLetter) ? fixedLetter : l)
            .Where(l => l is not null && !(l.Value.Length > 0 && l.Value.All(char.IsControl))).ToList()!;
    }

    /// <summary>The size most of the text is set in, from a few sample pages.</summary>
    internal static double BodySize(IEnumerable<Page> pages)
    {
        var sizes = new Dictionary<int, long>();
        foreach (var s in pages.SelectMany(Letters).Select(l => l.PointSize).Where(s => s > 0))
        {
            var bucket = (int)Math.Round(s * 2);
            sizes[bucket] = sizes.GetValueOrDefault(bucket) + 1;
        }
        return HistogramMedian(sizes);
    }

    /// <summary>Adds the blocks of one page to a document, images between the text by their place on the page.</summary>
    internal static void Reflow(Document doc, Page page, double body)
    {
        var (blocks, images) = ReadPage(page);
        var imageIndex = 0;
        foreach (var block in blocks)
        {
            while (imageIndex < images.Count && images[imageIndex].Top >= block.BoundingBox.Top)
                doc.Blocks.Add(images[imageIndex++].Image);
            AddBlock(doc, block, body);
        }
        while (imageIndex < images.Count)
            doc.Blocks.Add(images[imageIndex++].Image);
    }

    private static (List<TextBlock> Blocks, List<(double Top, ImageBlock Image)> Images) ReadPage(Page page)
    {
        var words = NearestNeighbourWordExtractor.Instance.GetWords(Letters(page)).ToList();
        var blocks = new List<TextBlock>();
        if (words.Count > 0)
            blocks.AddRange(UnsupervisedReadingOrderDetector.Instance.Get(DocstrumBoundingBoxes.Instance.GetBlocks(words)));

        var images = new List<(double Top, ImageBlock Image)>();
        try
        {
            foreach (var img in page.GetImages())
            {
                // Skip rules, bullets and other tiny decorations.
                if (img.BoundingBox.Width < 48 || img.BoundingBox.Height < 48)
                    continue;
                byte[]? data = null;
                if (img.TryGetPng(out var png))
                {
                    // A picture of one flat colour is the shadow or shade of something, cut out by a mask that is not
                    // read here. It packs down to almost nothing.
                    if (png.Length * 8.0 / Math.Max(1, (double)img.WidthInSamples * img.HeightInSamples) < 0.05)
                        continue;
                    data = png;
                }
                else if (img.RawBytes.Length > 2 && img.RawBytes[0] == 0xFF && img.RawBytes[1] == 0xD8)
                    data = img.RawBytes.ToArray();
                var mime = OdtReader.DetectImageMime(data);
                if (data is null || mime is null)
                    continue;
                images.Add((img.BoundingBox.Top, new ImageBlock(data, mime) { WidthMm = img.BoundingBox.Width * PointsToMm }));
            }
        }
        catch (Exception)
        {
            // An unreadable image never stops the text from showing.
        }
        images.Sort((a, b) => b.Item1.CompareTo(a.Item1));
        return (blocks, images);
    }

    private sealed record Line(string Text, double Size, double Top, double Bottom, bool Bold);

    /// <summary>
    /// Splits a block into paragraphs. Page segmentation often merges a heading, its paragraph and a list
    /// into one block, so a new paragraph starts where the font size changes, the gap between lines grows,
    /// or a line begins with a list marker.
    /// </summary>
    private static void AddBlock(Document doc, TextBlock block, double body)
    {
        var lines = block.TextLines
            .Select(l =>
            {
                var letters = l.Words.SelectMany(w => w.Letters).ToList();
                var size = Median(letters.Select(x => x.PointSize).Where(x => x > 0).ToList());
                var bold = letters.Count(x => x.FontName?.Contains("Bold", StringComparison.OrdinalIgnoreCase) == true) * 2 > letters.Count;
                return new Line(l.Text.Trim(), size, l.BoundingBox.Top, l.BoundingBox.Bottom, bold);
            })
            .Where(l => l.Text.Length > 0)
            .ToList();
        if (lines.Count == 0)
            return;

        var gaps = new List<double>();
        for (var i = 1; i < lines.Count; i++)
            gaps.Add(lines[i - 1].Bottom - lines[i].Top);
        var typicalGap = Median(gaps.Where(g => g >= 0).ToList());

        var current = new List<Line> { lines[0] };
        for (var i = 1; i < lines.Count; i++)
        {
            var prev = lines[i - 1];
            var line = lines[i];
            var sizeChange = Math.Abs(line.Size - prev.Size) > Math.Max(prev.Size, 1) * 0.15;
            var wideGap = gaps[i - 1] > Math.Max(typicalGap * 1.6, line.Size * 0.5);
            if (sizeChange || wideGap || ListMarker(line.Text) is not null || line.Bold != prev.Bold)
            {
                AddParagraph(doc, current, body);
                current = new List<Line>();
            }
            current.Add(line);
        }
        AddParagraph(doc, current, body);
    }

    private static void AddParagraph(Document doc, List<Line> lines, double body)
    {
        var text = JoinLines(lines.Select(l => l.Text));
        // A bare page number is page furniture, not content.
        if (text.Length == 0 || (text.Length <= 4 && text.All(char.IsDigit)))
            return;
        var size = Median(lines.Select(l => l.Size).ToList());
        var bold = lines.All(l => l.Bold);

        if (ListMarker(text) is { } marker)
        {
            var ordered = char.IsDigit(marker[0]);
            var item = new Paragraph();
            item.Runs.Add(new Run(text[marker.Length..].TrimStart(), bold ? new TextStyle { Bold = true } : TextStyle.Plain));
            if (doc.Blocks.LastOrDefault() is ListBlock list && list.Ordered == ordered)
                list.Items.Add([item]);
            else
                doc.Blocks.Add(new ListBlock { Ordered = ordered, Items = { new List<Block> { item } } });
            return;
        }

        if (body > 0 && size >= body * 1.25 && text.Length < 200)
        {
            var h = new Heading(size >= body * 1.7 ? 1 : 2);
            h.Runs.Add(new Run(text, TextStyle.Plain));
            doc.Blocks.Add(h);
            return;
        }
        if (bold && text.Length < 120 && !text.EndsWith('.'))
        {
            var h = new Heading(3);
            h.Runs.Add(new Run(text, TextStyle.Plain));
            doc.Blocks.Add(h);
            return;
        }
        var p = new Paragraph();
        p.Runs.Add(new Run(text, bold ? new TextStyle { Bold = true } : TextStyle.Plain));
        doc.Blocks.Add(p);
    }

    /// <summary>The list marker a line starts with, such as a bullet, "1." or "a)", or null.</summary>
    public static string? ListMarker(string text)
    {
        if (text.Length < 2)
            return null;
        if ("\u2022\u25E6\u25AA\u25CF\u2013\u2023\u2043\u00B7".Contains(text[0]) && char.IsWhiteSpace(text[1]))
            return text[..1];
        var m = System.Text.RegularExpressions.Regex.Match(text, @"^(\d{1,3}|[a-z])[.)]\s");
        return m.Success ? m.Value.TrimEnd() : null;
    }

    /// <summary>Joins the lines of a block into one paragraph, rejoining words hyphenated at a line end.</summary>
    public static string JoinLines(IEnumerable<string> lines)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0)
                continue;
            if (sb.Length > 0)
            {
                var last = sb[^1];
                if (last is '-' or '­' && sb.Length > 1 && char.IsLetter(sb[^2]) && char.IsLower(line[0]))
                    sb.Length--;
                else
                    sb.Append(' ');
            }
            sb.Append(line);
        }
        return sb.ToString();
    }

    /// <summary>Median font size from a histogram in half point buckets.</summary>
    private static double HistogramMedian(Dictionary<int, long> histogram)
    {
        var total = histogram.Values.Sum();
        var seen = 0L;
        foreach (var (bucket, count) in histogram.OrderBy(h => h.Key))
        {
            seen += count;
            if (seen * 2 >= total)
                return bucket / 2.0;
        }
        return 0;
    }

    private static double Median(List<double> values)
    {
        if (values.Count == 0)
            return 0;
        var sorted = values.OrderBy(v => v).ToList();
        return sorted[sorted.Count / 2];
    }
}
