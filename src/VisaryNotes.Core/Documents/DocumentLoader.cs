using VisaryNotes.Core.Rendering;
using static VisaryNotes.Core.Localization.L;

namespace VisaryNotes.Core.Documents;

public enum DocumentKind
{
    Markdown,
    PlainText,
    Rtf,
    Odt,
    Unsupported,
    // Stored in the library database as numbers, so new kinds go at the end.
    Docx,
    Doc,
    Pdf,
    Xlsx,
    Xls,
    Csv,
    Pptx,
    Ppt,
    /// <summary>A Word, Excel or PowerPoint file with a password, until it is opened for the first time and turns out to be one of the above.</summary>
    Locked
}

/// <summary>A document opened for viewing, ready to render in either view mode.</summary>
public sealed class LoadedDocument : IDisposable
{
    public required string FileName { get; init; }
    public required DocumentKind Kind { get; init; }
    public Document? Model { get; init; }
    public string? Markdown { get; init; }

    /// <summary>Set for a PDF, which is read page by page instead of all at once.</summary>
    public PdfSession? Pdf { get; init; }

    public string Title => Kind == DocumentKind.Markdown
        ? MarkdownRenderer.TitleOf(Markdown ?? "")
        : (Pdf?.Title ?? Model?.Title) is { } title && !string.IsNullOrWhiteSpace(title) ? title : FileName;

    /// <summary>False only for a scanned PDF, which has pages but no text to reflow, search or quote.</summary>
    public bool HasText => Pdf?.HasText ?? true;

    public bool IsSheet => Model?.Format == DocumentFormat.Sheet;
    public bool IsSlides => Model?.Format == DocumentFormat.Slides;

    /// <summary>True when the page asks for its parts as the reader moves, instead of holding everything.</summary>
    public bool IsPaged => Pdf is not null || IsSlides;

    public int PageCount => Pdf?.Pages.Count ?? (IsSlides ? Model!.Slides.Count : 0);

    /// <summary>False when there is only one way to show the file: Markdown, and the older PowerPoint format.</summary>
    public bool HasOriginal => Kind is not (DocumentKind.Markdown or DocumentKind.Ppt);

    /// <summary>The way a file opens the first time. Pages, slides and tables show as they are; text is reflowed.</summary>
    public static ViewMode FirstView(DocumentKind kind) =>
        kind is DocumentKind.Pdf or DocumentKind.Pptx or DocumentKind.Xlsx or DocumentKind.Xls or DocumentKind.Csv ? ViewMode.Original : ViewMode.Reading;

    /// <summary>The contents of one page or slide for the page's vnPageFlow. A PDF page in Original view is drawn by the app instead.</summary>
    public string PageHtml(int page, ViewMode mode)
    {
        if (Pdf is not null)
            return HtmlRenderer.Fragment(Pdf.Blocks(page));
        if (!IsSlides || page < 1 || page > Model!.Slides.Count)
            return "";
        var slide = Model.Slides[page - 1];
        return mode == ViewMode.Original && HasOriginal ? SlideRenderer.Draw(slide, Model.Page) : HtmlRenderer.Fragment(slide.ToBlocks());
    }

    /// <summary>
    /// Every match of some text in a file that is not all in the page at once: the page or sheet, the place of the
    /// match on that page, and for a workbook the row.
    /// </summary>
    public IEnumerable<(int Page, int At, int Row)> Find(string query, CancellationToken cancel = default)
    {
        var needle = Flat(query);
        if (needle.Length == 0)
            yield break;
        if (IsSheet)
        {
            for (var s = 0; s < Model!.Sheets.Count; s++)
                for (var r = 0; r < Model.Sheets[s].Rows.Count; r++)
                {
                    cancel.ThrowIfCancellationRequested();
                    if (Model.Sheets[s].Rows[r].Cells.Values.Any(c => Flat(c.Text).Contains(needle, StringComparison.OrdinalIgnoreCase)))
                        yield return (s + 1, 0, r);
                }
            yield break;
        }
        for (var p = 1; p <= PageCount; p++)
        {
            cancel.ThrowIfCancellationRequested();
            var text = Flat(Pdf?.PageText(p) ?? string.Join('\n', Model!.Slides[p - 1].ToBlocks().Select(PlainOf)));
            var at = 0;
            for (var i = text.IndexOf(needle, StringComparison.OrdinalIgnoreCase); i >= 0; i = text.IndexOf(needle, i + needle.Length, StringComparison.OrdinalIgnoreCase))
                yield return (p, at++, 0);
        }
    }

    private static string PlainOf(Block b)
    {
        var sb = new System.Text.StringBuilder();
        b.AppendPlainText(sb);
        return sb.ToString();
    }

    private static string Flat(string s) => string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    public void Dispose() => Pdf?.Dispose();

    public string Html(ViewMode mode, ReaderSettings settings, IReadOnlyCollection<HighlightMark>? highlights = null)
    {
        if (Pdf is not null)
            return HtmlRenderer.RenderPdf(Pdf, mode, settings, highlights);
        if (IsSheet)
            return HtmlRenderer.RenderSheets(Model!, mode, settings, highlights);
        if (IsSlides)
            return HtmlRenderer.RenderSlides(Model!, HasOriginal ? mode : ViewMode.Reading, settings, highlights);
        if (Kind == DocumentKind.Markdown)
            return HtmlRenderer.Page(MarkdownRenderer.ToHtml(Markdown ?? ""), ViewMode.Reading, settings, null, highlights);
        return HtmlRenderer.Render(Model!, mode, settings, highlights);
    }

    /// <summary>All the text, for search. A PDF is read here page by page, so call it off the UI thread.</summary>
    public string PlainText(CancellationToken cancel = default, int most = int.MaxValue)
    {
        if (Kind == DocumentKind.Markdown)
            return MarkdownRenderer.ToPlainText(Markdown ?? "");
        if (Pdf is null)
            return Model?.PlainText() ?? "";
        var sb = new System.Text.StringBuilder();
        for (var n = 1; n <= Pdf.Pages.Count && sb.Length < most; n++)
        {
            cancel.ThrowIfCancellationRequested();
            sb.AppendLine(Pdf.PageText(n)).AppendLine();
        }
        return sb.ToString().Trim();
    }
}

/// <summary>Chooses a reader by file extension and MIME type.</summary>
public static class DocumentLoader
{
    public static DocumentKind KindOf(string fileName, string? mimeType = null)
    {
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        return ext switch
        {
            ".md" or ".markdown" or ".mdown" or ".mkd" => DocumentKind.Markdown,
            ".txt" or ".text" or ".log" => DocumentKind.PlainText,
            ".rtf" => DocumentKind.Rtf,
            ".odt" or ".fodt" => DocumentKind.Odt,
            ".docx" or ".docm" or ".dotx" => DocumentKind.Docx,
            ".doc" or ".dot" => DocumentKind.Doc,
            ".pdf" => DocumentKind.Pdf,
            ".xlsx" or ".xlsm" or ".xltx" => DocumentKind.Xlsx,
            ".xls" or ".xlt" => DocumentKind.Xls,
            ".csv" or ".tsv" => DocumentKind.Csv,
            ".pptx" or ".pptm" or ".ppsx" or ".potx" => DocumentKind.Pptx,
            ".ppt" or ".pps" => DocumentKind.Ppt,
            _ => mimeType switch
            {
                "text/markdown" or "text/x-markdown" => DocumentKind.Markdown,
                "application/rtf" or "text/rtf" => DocumentKind.Rtf,
                "application/vnd.oasis.opendocument.text" => DocumentKind.Odt,
                "application/vnd.openxmlformats-officedocument.wordprocessingml.document" => DocumentKind.Docx,
                "application/msword" => DocumentKind.Doc,
                "application/pdf" => DocumentKind.Pdf,
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet" => DocumentKind.Xlsx,
                "application/vnd.ms-excel" => DocumentKind.Xls,
                "text/csv" or "text/comma-separated-values" or "text/tab-separated-values" => DocumentKind.Csv,
                "application/vnd.openxmlformats-officedocument.presentationml.presentation" => DocumentKind.Pptx,
                "application/vnd.ms-powerpoint" => DocumentKind.Ppt,
                "text/plain" => DocumentKind.PlainText,
                _ => DocumentKind.Unsupported
            }
        };
    }

    /// <summary>Reads a file. Whatever is wrong with it, the only exception is a DocumentReadException that says so in words.</summary>
    /// <param name="password">For a protected PDF or Office file. Without the right one a PasswordNeededException is thrown.</param>
    public static LoadedDocument Load(Stream stream, string fileName, string? mimeType = null, string? password = null)
    {
        var bytes = ReadLimits.ReadAll(stream);
        if (bytes.Length == 0)
            throw new DocumentReadException(T("This file is empty. It may not have been downloaded completely."));
        try
        {
            return Load(bytes, fileName, mimeType, password);
        }
        catch (Exception ex) when (ex is not DocumentReadException)
        {
            throw new DocumentReadException(T("This file is damaged or was not downloaded completely."), ex);
        }
    }

    private static LoadedDocument Load(byte[] bytes, string fileName, string? mimeType, string? password)
    {
        var kind = Sniff(bytes, KindOf(fileName, mimeType));
        var stream = new MemoryStream(bytes);
        return kind switch
        {
            DocumentKind.Markdown => new LoadedDocument
            {
                FileName = fileName,
                Kind = kind,
                Markdown = PlainTextReader.Decode(ReadLimits.ReadAll(stream)).Text
            },
            DocumentKind.PlainText => new LoadedDocument { FileName = fileName, Kind = kind, Model = PlainTextReader.Read(stream, fileName) },
            DocumentKind.Rtf => new LoadedDocument { FileName = fileName, Kind = kind, Model = RtfReader.Read(stream, fileName) },
            DocumentKind.Odt => new LoadedDocument { FileName = fileName, Kind = kind, Model = OdtReader.Read(stream, fileName) },
            DocumentKind.Docx => new LoadedDocument { FileName = fileName, Kind = kind, Model = DocxReader.Read(stream, fileName) },
            DocumentKind.Doc => new LoadedDocument { FileName = fileName, Kind = kind, Model = DocReader.Read(stream, fileName) },
            DocumentKind.Pdf => new LoadedDocument { FileName = fileName, Kind = kind, Pdf = PdfSession.Open(bytes, fileName, password) },
            DocumentKind.Xlsx => new LoadedDocument { FileName = fileName, Kind = kind, Model = XlsxReader.Read(stream, fileName) },
            DocumentKind.Xls => new LoadedDocument { FileName = fileName, Kind = kind, Model = XlsReader.Read(stream, fileName) },
            DocumentKind.Csv => new LoadedDocument { FileName = fileName, Kind = kind, Model = CsvReader.Read(stream, fileName) },
            DocumentKind.Pptx => new LoadedDocument { FileName = fileName, Kind = kind, Model = PptxReader.Read(stream, fileName) },
            DocumentKind.Ppt => new LoadedDocument { FileName = fileName, Kind = kind, Model = PptReader.Read(stream, fileName) },
            DocumentKind.Locked => Load(OfficeCrypto.Open(new CompoundFile(bytes), password), fileName, mimeType, null),
            _ => throw new UnsupportedDocumentException()
        };
    }

    /// <summary>
    /// What a file really is. Files are often sent with the wrong ending, or none, so the contents decide whenever they
    /// can: every office format and PDF is known by its first bytes and, inside a zip or an older Office file, by the
    /// parts it holds. Text formats keep what their name says.
    /// </summary>
    public static DocumentKind Sniff(byte[] bytes, DocumentKind byName)
    {
        if (bytes.Length < 8)
            return byName;
        if (bytes[0] == 'P' && bytes[1] == 'K')
            return InsideZip(bytes) ?? byName;
        if (bytes[0] == 0xD0 && bytes[1] == 0xCF && bytes[2] == 0x11 && bytes[3] == 0xE0)
            return InsideOldOffice(bytes) ?? byName;
        var head = System.Text.Encoding.ASCII.GetString(bytes, 0, Math.Min(bytes.Length, 1024));
        if (head.StartsWith("{\\rtf", StringComparison.Ordinal))
            return DocumentKind.Rtf;
        if (head.Contains("%PDF-", StringComparison.Ordinal))
            return DocumentKind.Pdf;
        // Many programs export "Excel" files that are tables of text.
        if (byName is DocumentKind.Xls or DocumentKind.Xlsx && !bytes.AsSpan(0, Math.Min(bytes.Length, 1024)).Contains((byte)0) && !head.Contains('<'))
            return DocumentKind.Csv;
        if (byName == DocumentKind.Unsupported && LooksLikeText(bytes))
            return DocumentKind.PlainText;
        return byName;
    }

    private static DocumentKind? InsideZip(byte[] bytes)
    {
        try
        {
            using var zip = new System.IO.Compression.ZipArchive(new MemoryStream(bytes), System.IO.Compression.ZipArchiveMode.Read);
            foreach (var e in zip.Entries.Take(ReadLimits.MaxZipEntries))
            {
                if (e.FullName.StartsWith("word/", StringComparison.OrdinalIgnoreCase)) return DocumentKind.Docx;
                if (e.FullName.StartsWith("xl/", StringComparison.OrdinalIgnoreCase)) return DocumentKind.Xlsx;
                if (e.FullName.StartsWith("ppt/", StringComparison.OrdinalIgnoreCase)) return DocumentKind.Pptx;
            }
            if (zip.GetEntry("mimetype") is { } mime)
            {
                using var reader = new StreamReader(mime.Open());
                return reader.ReadToEnd().Trim() == "application/vnd.oasis.opendocument.text" ? DocumentKind.Odt : DocumentKind.Unsupported;
            }
            return DocumentKind.Unsupported;
        }
        catch (InvalidDataException)
        {
            // A damaged zip: its reader says so in words.
            return null;
        }
    }

    private static DocumentKind? InsideOldOffice(byte[] bytes)
    {
        try
        {
            var file = new CompoundFile(bytes);
            if (file.Has("WordDocument")) return DocumentKind.Doc;
            if (file.Has("Workbook") || file.Has("Book")) return DocumentKind.Xls;
            if (file.Has("PowerPoint Document")) return DocumentKind.Ppt;
            if (file.Has("EncryptedPackage")) return DocumentKind.Locked;
            return DocumentKind.Unsupported;
        }
        catch (DocumentReadException)
        {
            return null;
        }
    }

    private static bool LooksLikeText(byte[] bytes)
    {
        var part = bytes.AsSpan(0, Math.Min(bytes.Length, 4096));
        var odd = 0;
        foreach (var b in part)
            if (b < 32 && b is not (9 or 10 or 12 or 13))
                odd++;
        return odd == 0;
    }

    /// <summary>True for formats whose bytes are not text, so the plain text fallback would show garbage.</summary>
    public static bool IsBinary(DocumentKind kind) => kind is not (DocumentKind.Markdown or DocumentKind.PlainText or DocumentKind.Rtf or DocumentKind.Csv or DocumentKind.Unsupported);

    /// <summary>The fallback the viewer offers when a file cannot be parsed: show it as plain text.</summary>
    public static LoadedDocument AsPlainText(byte[] bytes, string fileName) => new()
    {
        FileName = fileName,
        Kind = DocumentKind.PlainText,
        Model = PlainTextReader.Read(new MemoryStream(bytes), fileName)
    };

    /// <summary>
    /// The name with an ending that fits what the file is. Chats often leave the ending off or change it, and other
    /// apps, and a computer after a backup, go by the ending.
    /// </summary>
    public static string WithExtension(string fileName, DocumentKind kind)
    {
        if (kind is DocumentKind.Unsupported or DocumentKind.Locked || KindOf(fileName) == kind)
            return fileName;
        var ext = "." + Badge(kind).ToLowerInvariant();
        var own = Path.GetExtension(fileName);
        // Only a real ending is replaced: in "Notes 1.2 final" the dot is part of the name.
        var known = KindOf(fileName) != DocumentKind.Unsupported || own.Equals(".bin", StringComparison.OrdinalIgnoreCase) || own == ".";
        return (known ? Path.GetFileNameWithoutExtension(fileName) : fileName) + ext;
    }

    /// <summary>A file size in the words people know from other apps, such as "340 KB" or "2.1 MB".</summary>
    public static string SizeText(long bytes) => bytes < 1024 * 1024
        ? $"{Math.Ceiling(bytes / 1024.0).ToString("0", Localization.L.Culture)} KB"
        : $"{(bytes / (1024.0 * 1024)).ToString("0.#", Localization.L.Culture)} MB";

    public static string Badge(DocumentKind kind) => kind switch
    {
        DocumentKind.Markdown => "MD",
        DocumentKind.PlainText => "TXT",
        DocumentKind.Rtf => "RTF",
        DocumentKind.Odt => "ODT",
        DocumentKind.Docx => "DOCX",
        DocumentKind.Doc => "DOC",
        DocumentKind.Pdf => "PDF",
        DocumentKind.Xlsx => "XLSX",
        DocumentKind.Xls => "XLS",
        DocumentKind.Csv => "CSV",
        DocumentKind.Pptx => "PPTX",
        DocumentKind.Ppt => "PPT",
        _ => "?"
    };
}
