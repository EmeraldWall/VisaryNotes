using System.Text;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Exceptions;
using UglyToad.PdfPig.Outline;
using UglyToad.PdfPig.Tokens;
using static VisaryNotes.Core.Localization.L;

namespace VisaryNotes.Core.Documents;

/// <summary>A word on a PDF page. The box is in fractions of the page, measured from its top left corner.</summary>
public readonly record struct PdfWord(string Text, double X, double Y, double Width, double Height, bool EndsLine);

/// <summary>
/// An open PDF, read one page at a time. Opening only reads the page list, so a long file shows its first page at
/// once even on an old phone; the text, the selectable words and the reflowed blocks of a page are worked out when
/// that page is needed. Reading every page first took seconds on a fast computer for a hundred page file.
/// Calls are safe from any thread, one at a time.
/// </summary>
public sealed class PdfSession : IDisposable
{
    private const double PointsToMm = 25.4 / 72;
    /// <summary>Pages looked at to learn the body text size, which decides what counts as a heading.</summary>
    private const int SamplePages = 5;

    private readonly PdfDocument _pdf;
    private readonly Lock _gate = new();
    private readonly Dictionary<int, string> _text = new();
    private double? _bodySize;
    private bool? _hasText;
    private bool _closed;

    private PdfSession(PdfDocument pdf, string fileName)
    {
        _pdf = pdf;
        var title = pdf.Information.Title?.Trim();
        Title = string.IsNullOrEmpty(title) ? Path.GetFileNameWithoutExtension(fileName) : title;
        var author = pdf.Information.Author?.Trim();
        Author = string.IsNullOrEmpty(author) ? null : author;
        Pages = ReadSizes();
    }

    public string Title { get; }
    public string? Author { get; }

    /// <summary>The size of every page, in order.</summary>
    public IReadOnlyList<PageSetup> Pages { get; }

    public static PdfSession Open(byte[] bytes, string fileName, string? password = null)
    {
        if (bytes.Length < 5 || !Encoding.ASCII.GetString(bytes, 0, Math.Min(bytes.Length, 1024)).Contains("%PDF-"))
            throw new DocumentReadException(T("This file is damaged or was not downloaded completely."));
        try
        {
            return new PdfSession(PdfDocument.Open(bytes, new ParsingOptions { UseLenientParsing = true, Password = password ?? "" }), fileName);
        }
        catch (PdfDocumentEncryptedException)
        {
            throw new PasswordNeededException();
        }
        catch (Exception ex) when (ex is not DocumentReadException)
        {
            throw new DocumentReadException(T("This file is damaged or was not downloaded completely."), ex);
        }
    }

    /// <summary>False for a scan: none of the sampled pages has any text.</summary>
    public bool HasText
    {
        get
        {
            lock (_gate)
            {
                return _hasText ??= Sample().Any(n => TryPage(n)?.Letters.Any(l => !string.IsNullOrWhiteSpace(l.Value)) == true);
            }
        }
    }

    /// <summary>The words of a page in the order the file draws them, which is almost always reading order.</summary>
    public IReadOnlyList<PdfWord> Words(int page)
    {
        lock (_gate)
        {
            return TryPage(page) is { } p ? ReadWords(p) : [];
        }
    }

    /// <summary>The plain text of a page, one line per line on the page. Used for search.</summary>
    public string PageText(int page)
    {
        lock (_gate)
        {
            if (_text.TryGetValue(page, out var known))
                return known;
            var sb = new StringBuilder();
            foreach (var w in TryPage(page) is { } p ? ReadWords(p) : [])
                sb.Append(w.Text).Append(w.EndsLine ? '\n' : ' ');
            return _text[page] = sb.ToString().TrimEnd();
        }
    }

    /// <summary>How often a page contains some text, ignoring case and line breaks.</summary>
    public int Count(int page, string query)
    {
        var needle = Flat(query);
        if (needle.Length == 0)
            return 0;
        var text = Flat(PageText(page));
        var count = 0;
        for (var i = text.IndexOf(needle, StringComparison.OrdinalIgnoreCase); i >= 0; i = text.IndexOf(needle, i + needle.Length, StringComparison.OrdinalIgnoreCase))
            count++;
        return count;
    }

    /// <summary>A page reflowed into headings, paragraphs, lists and images for Reading view.</summary>
    public IReadOnlyList<Block> Blocks(int page)
    {
        lock (_gate)
        {
            if (TryPage(page) is not { } p)
                return [];
            _bodySize ??= PdfReader.BodySize(Sample().Select(TryPage).OfType<Page>());
            var doc = new Document { Format = DocumentFormat.Pdf };
            try
            {
                PdfReader.Reflow(doc, p, _bodySize.Value);
            }
            catch (Exception)
            {
                // The layout of a few odd pages cannot be worked out. Their lines are then shown as they come.
                doc.Blocks.Clear();
                foreach (var line in PageText(page).Split('\n').Where(l => l.Length > 0))
                    doc.Blocks.Add(new Paragraph { Runs = { new Run(line, TextStyle.Plain) } });
            }
            return doc.Blocks;
        }
    }

    /// <summary>The file's own table of contents: level, title and page.</summary>
    public IReadOnlyList<(int Level, string Title, int Page)> Outline()
    {
        lock (_gate)
        {
            var list = new List<(int, string, int)>();
            try
            {
                if (!_closed && _pdf.TryGetBookmarks(out var marks))
                    foreach (var node in marks.GetNodes().OfType<DocumentBookmarkNode>())
                        if (!string.IsNullOrWhiteSpace(node.Title))
                            list.Add((node.Level + 1, node.Title.Trim(), Math.Clamp(node.PageNumber, 1, Math.Max(1, Pages.Count))));
            }
            catch (Exception)
            {
                // A damaged outline only means there is no table of contents.
            }
            return list;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_closed)
                return;
            _closed = true;
            _pdf.Dispose();
        }
    }

    private static string Flat(string s) => string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>The first pages, and a few from further in for files that open with a cover or a scan.</summary>
    private IEnumerable<int> Sample()
    {
        var count = Pages.Count;
        return Enumerable.Range(1, Math.Min(SamplePages, count)).Concat([count / 3, count / 2, count]).Where(n => n >= 1).Distinct();
    }

    private Page? TryPage(int n)
    {
        if (_closed || n < 1 || n > _pdf.NumberOfPages)
            return null;
        try
        {
            return _pdf.GetPage(n);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static List<PdfWord> ReadWords(Page page)
    {
        var words = new List<PdfWord>();
        if (page.Width <= 0 || page.Height <= 0)
            return words;
        var sb = new StringBuilder();
        double left = 0, right = 0, baseline = 0, size = 0;

        void Close(bool endsLine)
        {
            if (sb.Length > 0)
            {
                var height = size * 1.15;
                var top = page.Height - baseline - size * 0.9;
                words.Add(new PdfWord(sb.ToString(), left / page.Width, top / page.Height, Math.Max(0.5, right - left) / page.Width, height / page.Height, endsLine));
                sb.Clear();
            }
            else if (endsLine && words.Count > 0)
            {
                words[^1] = words[^1] with { EndsLine = true };
            }
        }

        foreach (var letter in PdfReader.Letters(page))
        {
            var box = letter.BoundingBox;
            var letterSize = letter.PointSize > 0 ? letter.PointSize : Math.Max(1, box.Height);
            var y = letter.StartBaseLine.Y;
            var x = letter.StartBaseLine.X;
            if (sb.Length > 0 || words.Count > 0)
            {
                var newLine = Math.Abs(y - baseline) > Math.Max(size, letterSize) * 0.4 || x < left - letterSize;
                if (newLine)
                    Close(endsLine: true);
                else if (sb.Length > 0 && x - right > letterSize * 0.2)
                    Close(endsLine: false);
            }
            if (string.IsNullOrWhiteSpace(letter.Value))
            {
                Close(endsLine: false);
                // Keeps the position, so the next letter is compared with the end of the space.
                right = letter.EndBaseLine.X;
                baseline = y;
                continue;
            }
            if (sb.Length == 0)
            {
                left = x;
                size = letterSize;
            }
            sb.Append(letter.Value);
            right = Math.Max(letter.EndBaseLine.X, x);
            baseline = y;
            size = Math.Max(size, letterSize);
        }
        Close(endsLine: true);
        return words;
    }

    // Page sizes come from the page tree alone. Asking the library for a page would parse everything drawn on it.

    private List<PageSetup> ReadSizes()
    {
        var sizes = new List<PageSetup>();
        try
        {
            if (_pdf.Structure.Catalog.CatalogDictionary.TryGet(NameToken.Pages, out var root))
                Walk(root, null, null, 0, sizes, 0);
        }
        catch (Exception)
        {
            // Missing sizes are filled in below.
        }
        while (sizes.Count < _pdf.NumberOfPages)
            sizes.Add(Size(PageSetup.A4.WidthMm, PageSetup.A4.HeightMm));
        if (sizes.Count > _pdf.NumberOfPages)
            sizes.RemoveRange(_pdf.NumberOfPages, sizes.Count - _pdf.NumberOfPages);
        return sizes;
    }

    private static PageSetup Size(double widthMm, double heightMm) => new(widthMm, heightMm, 0, 0, 0, 0);

    private IToken Resolve(IToken token)
    {
        for (var i = 0; i < 32 && token is IndirectReferenceToken reference; i++)
            token = _pdf.Structure.GetObject(reference.Data).Data;
        return token;
    }

    private void Walk(IToken token, double[]? media, double[]? crop, int rotate, List<PageSetup> sizes, int depth)
    {
        if (depth > ReadLimits.MaxNestingDepth || sizes.Count >= _pdf.NumberOfPages || Resolve(token) is not DictionaryToken node)
            return;
        media = Box(node, NameToken.MediaBox) ?? media;
        crop = Box(node, NameToken.CropBox) ?? crop;
        if (node.TryGet(NameToken.Rotate, out var r) && Resolve(r) is NumericToken turn)
            rotate = turn.Int;
        if (node.TryGet(NameToken.Kids, out var kids) && Resolve(kids) is ArrayToken children)
        {
            foreach (var child in children.Data)
                Walk(child, media, crop, rotate, sizes, depth + 1);
            return;
        }
        var box = crop ?? media;
        var width = box is null ? 0 : Math.Abs(box[2] - box[0]) * PointsToMm;
        var height = box is null ? 0 : Math.Abs(box[3] - box[1]) * PointsToMm;
        if (width < 1 || height < 1)
            (width, height) = (PageSetup.A4.WidthMm, PageSetup.A4.HeightMm);
        sizes.Add(rotate % 180 == 0 ? Size(width, height) : Size(height, width));
    }

    private double[]? Box(DictionaryToken node, NameToken name)
    {
        if (!node.TryGet(name, out var token) || Resolve(token) is not ArrayToken { Length: >= 4 } array)
            return null;
        var values = array.Data.Take(4).Select(t => (Resolve(t) as NumericToken)?.Double).ToArray();
        return values.All(v => v is not null) ? values.Select(v => v!.Value).ToArray() : null;
    }
}
