using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Writer;
using static VisaryNotes.Core.Localization.L;

namespace VisaryNotes.Core.Documents;

/// <summary>One page of a new PDF: which file and page it comes from, and how far it is turned to the right.</summary>
/// <param name="Page">Counted from 1.</param>
/// <param name="Turn">0, 90, 180 or 270, on top of how the page already stands.</param>
public sealed record PdfPagePick(int File, int Page, int Turn = 0);

/// <summary>A photo to make a page of, as a JPEG with its size in pixels.</summary>
public sealed record PhotoPage(byte[] Jpeg, int Width, int Height);

/// <summary>
/// Makes a new PDF from pages of others, or from photos. The new file is written from the start and holds only the
/// pages asked for, so a page that was taken out is really gone.
/// </summary>
public static class PdfOrganizer
{
    /// <summary>The longer side of a sheet of A4 in points.</summary>
    private const double LongSide = 841.89;

    internal static PdfDocument Open(byte[] file)
    {
        PdfDocument pdf;
        try
        {
            pdf = PdfDocument.Open(file, new ParsingOptions { UseLenientParsing = true });
        }
        catch (Exception ex)
        {
            throw new EditRefusedException(ex is UglyToad.PdfPig.Exceptions.PdfDocumentEncryptedException ? T("This PDF is protected against changes.") : T("This file cannot be changed here."));
        }
        if (pdf.IsEncrypted)
        {
            pdf.Dispose();
            throw new EditRefusedException(T("This PDF is protected against changes."));
        }
        return pdf;
    }

    /// <summary>How many pages a file has that may be changed.</summary>
    /// <exception cref="EditRefusedException">The file is protected, or too damaged to change.</exception>
    public static int PagesOf(byte[] file)
    {
        using var pdf = Open(file);
        return pdf.NumberOfPages;
    }

    public static byte[] Build(IReadOnlyList<byte[]> files, IReadOnlyList<PdfPagePick> pages)
    {
        var open = files.Select(Open).ToList();
        try
        {
            return Build(open, pages);
        }
        finally
        {
            open.ForEach(p => p.Dispose());
        }
    }

    internal static byte[] Rewrite(PdfDocument pdf) => Build([pdf], Enumerable.Range(1, pdf.NumberOfPages).Select(n => new PdfPagePick(0, n)).ToList());

    private static byte[] Build(IReadOnlyList<PdfDocument> files, IReadOnlyList<PdfPagePick> pages)
    {
        using var builder = new PdfDocumentBuilder();
        foreach (var pick in pages)
        {
            var page = builder.AddPage(files[pick.File], pick.Page);
            if (pick.Turn != 0)
                page.SetRotation(new PageRotationDegrees((files[pick.File].GetPage(pick.Page).Rotation.Value + pick.Turn) % 360));
        }
        return builder.Build();
    }

    /// <summary>A PDF with one photo on each page. The page takes the shape of the photo, so there are no white edges.</summary>
    public static byte[] FromPhotos(IEnumerable<PhotoPage> photos)
    {
        using var builder = new PdfDocumentBuilder();
        foreach (var photo in photos)
        {
            var scale = LongSide / Math.Max(photo.Width, photo.Height);
            var page = builder.AddPage(photo.Width * scale, photo.Height * scale);
            page.AddJpeg(photo.Jpeg, new PdfRectangle(0, 0, photo.Width * scale, photo.Height * scale));
        }
        return builder.Build();
    }
}
