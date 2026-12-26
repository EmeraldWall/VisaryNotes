using static VisaryNotes.Core.Localization.L;

namespace VisaryNotes.Core.Documents;

/// <summary>Guards that keep a malformed or hostile file from hanging or exhausting the app.</summary>
public static class ReadLimits
{
    public const long MaxFileBytes = 64L * 1024 * 1024;
    public const long MaxUncompressedBytes = 256L * 1024 * 1024;
    public const int MaxZipEntries = 5000;
    public const int MaxNestingDepth = 256;

    public static byte[] ReadAll(Stream stream)
    {
        using var ms = new MemoryStream();
        var buffer = new byte[81920];
        int n;
        while ((n = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (ms.Length + n > MaxFileBytes)
                throw new DocumentReadException(T("This file is too large to open on a phone."));
            ms.Write(buffer, 0, n);
        }
        return ms.ToArray();
    }
}

/// <summary>The file is fine but of a kind the app does not read, such as a video or an app.</summary>
public sealed class UnsupportedDocumentException() : DocumentReadException(T("VisaryNotes cannot open this kind of file. It opens Word, Excel, PowerPoint, PDF, OpenDocument, RTF, CSV, Markdown and text files."));

/// <summary>The file needs a password, or the one given was wrong.</summary>
public sealed class PasswordNeededException() : DocumentReadException(T("This file is password protected."));

public class DocumentReadException : Exception
{
    public DocumentReadException(string message, Exception? inner = null) : base(message, inner) { }
}
