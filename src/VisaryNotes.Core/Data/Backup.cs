using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using VisaryNotes.Core.Documents;
using static VisaryNotes.Core.Localization.L;

namespace VisaryNotes.Core.Data;

/// <summary>What a restore brought in.</summary>
public sealed record RestoreResult(int Notes, int Documents, int Skipped, IReadOnlyDictionary<string, string> Settings);

/// <summary>
/// The whole Library in one ordinary .zip file: every note as a Markdown file anyone can open, every document as it
/// was received, and library.json with what ties them together. Restoring adds to what is on the phone and never
/// overwrites it, so restoring twice, or onto a phone already in use, is safe.
/// </summary>
public static partial class Backup
{
    public const int Version = 1;
    private const string Index = "library.json";
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public sealed class Contents
    {
        public string App { get; set; } = "VisaryNotes";
        public int Version { get; set; } = Backup.Version;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public List<NoteItem> Notes { get; set; } = [];
        public List<DocumentItem> Documents { get; set; } = [];
        public List<Highlight> Highlights { get; set; } = [];
        public List<NoteLink> Links { get; set; } = [];
        public Dictionary<string, string> Settings { get; set; } = [];
    }

    public sealed class NoteItem
    {
        public int Id { get; set; }
        public string File { get; set; } = "";
        public bool Pinned { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime UpdatedAt { get; set; }
        public DateTime? DeletedAt { get; set; }
    }

    public sealed class DocumentItem
    {
        public string? File { get; set; }
        public DocumentEntry Entry { get; set; } = new();
    }

    [GeneratedRegex(@"visary-doc://(\d+)(?:/(\d+))?")]
    private static partial Regex Links();

    /// <param name="readFile">Opens a document's file, or returns null when it is no longer on the phone.</param>
    public static async Task WriteAsync(LibraryRepository repo, Stream output, Func<DocumentEntry, Stream?> readFile,
        IReadOnlyDictionary<string, string>? settings = null, CancellationToken cancel = default)
    {
        var (notes, documents, highlights, links) = await repo.ExportAllAsync().ConfigureAwait(false);
        var contents = new Contents { Highlights = highlights, Links = links, Settings = new(settings ?? new Dictionary<string, string>()) };
        using var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var n in notes)
        {
            cancel.ThrowIfCancellationRequested();
            var name = Unique(used, "notes/", Safe(n.Title.Length > 0 ? n.Title : "Note"), ".md");
            await using (var w = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false)))
                await w.WriteAsync(n.Body.AsMemory(), cancel).ConfigureAwait(false);
            contents.Notes.Add(new NoteItem { Id = n.Id, File = name, Pinned = n.Pinned, CreatedAt = n.CreatedAt, UpdatedAt = n.UpdatedAt, DeletedAt = n.DeletedAt });
        }
        foreach (var d in documents)
        {
            cancel.ThrowIfCancellationRequested();
            var item = new DocumentItem { Entry = d };
            await using var source = readFile(d);
            if (source is not null)
            {
                var ext = Path.GetExtension(d.DisplayName);
                item.File = Unique(used, "documents/", Safe(Path.GetFileNameWithoutExtension(d.DisplayName)), ext);
                // Office files and PDFs are compressed already; packing them again only costs time and battery.
                var level = d.Kind is DocumentKind.PlainText or DocumentKind.Markdown or DocumentKind.Rtf or DocumentKind.Doc ? CompressionLevel.Fastest : CompressionLevel.NoCompression;
                await using var target = zip.CreateEntry(item.File, level).Open();
                await source.CopyToAsync(target, cancel).ConfigureAwait(false);
            }
            contents.Documents.Add(item);
        }
        await using var index = zip.CreateEntry(Index).Open();
        await JsonSerializer.SerializeAsync(index, contents, Json, cancel).ConfigureAwait(false);
    }

    /// <param name="saveFile">Stores a document's file and returns where it is now.</param>
    public static async Task<RestoreResult> ReadAsync(LibraryRepository repo, Stream input, Func<string, Stream, Task<string>> saveFile, CancellationToken cancel = default)
    {
        ZipArchive zip;
        try
        {
            zip = new ZipArchive(input, ZipArchiveMode.Read, leaveOpen: true);
        }
        catch (InvalidDataException ex)
        {
            throw new DocumentReadException(T("This is not a VisaryNotes backup."), ex);
        }
        using var _ = zip;
        Contents contents;
        try
        {
            await using var index = (zip.GetEntry(Index) ?? throw new DocumentReadException(T("This is not a VisaryNotes backup."))).Open();
            contents = await JsonSerializer.DeserializeAsync<Contents>(index, Json, cancel).ConfigureAwait(false) ?? new Contents();
        }
        catch (JsonException ex)
        {
            throw new DocumentReadException(T("This backup is damaged and could not be read."), ex);
        }
        if (contents.App != "VisaryNotes")
            throw new DocumentReadException(T("This is not a VisaryNotes backup."));
        if (contents.Version > Version)
            throw new DocumentReadException(T("This backup was made by a newer version of VisaryNotes. Update the app, then restore it."));

        // Numbers differ from phone to phone, so everything that points at a document, highlight or note is renumbered.
        var docs = new Dictionary<int, int>();
        var marks = new Dictionary<int, int>();
        var notes = new Dictionary<int, int>();
        int addedDocs = 0, addedNotes = 0, skipped = 0;
        foreach (var item in contents.Documents)
        {
            cancel.ThrowIfCancellationRequested();
            var old = item.Entry.Id;
            if (item.File is null || zip.GetEntry(item.File) is not { } file)
            {
                // Its file was gone already when the backup was made. The entry still ties a quote to a name.
                item.Entry.InLibrary = false;
            }
            else
            {
                await using var stream = file.Open();
                item.Entry.Uri = await saveFile(item.Entry.DisplayName, stream).ConfigureAwait(false);
            }
            var (id, added) = await repo.RestoreDocumentAsync(item.Entry).ConfigureAwait(false);
            docs[old] = id;
            if (added) addedDocs++;
            else skipped++;
        }
        foreach (var h in contents.Highlights.Where(h => docs.ContainsKey(h.DocumentId)))
        {
            var old = h.Id;
            h.DocumentId = docs[h.DocumentId];
            marks[old] = await repo.RestoreHighlightCopyAsync(h).ConfigureAwait(false);
        }
        foreach (var item in contents.Notes)
        {
            cancel.ThrowIfCancellationRequested();
            if (zip.GetEntry(item.File) is not { } file)
                continue;
            using var reader = new StreamReader(file.Open(), Encoding.UTF8);
            var body = await reader.ReadToEndAsync(cancel).ConfigureAwait(false);
            body = Links().Replace(body, m => int.TryParse(m.Groups[1].Value, out var d) && docs.TryGetValue(d, out var to)
                ? DocumentLink.To(to, int.TryParse(m.Groups[2].Value, out var h) ? marks.GetValueOrDefault(h) : 0)
                : m.Value);
            var note = new Note { Body = body, Pinned = item.Pinned, CreatedAt = item.CreatedAt, UpdatedAt = item.UpdatedAt, DeletedAt = item.DeletedAt };
            var (id, added) = await repo.RestoreNoteAsync(note).ConfigureAwait(false);
            notes[item.Id] = id;
            if (added) addedNotes++;
            else skipped++;
        }
        foreach (var l in contents.Links)
            if (notes.TryGetValue(l.NoteId, out var n) && docs.TryGetValue(l.DocumentId, out var d))
                await repo.RestoreLinkAsync(new NoteLink { NoteId = n, DocumentId = d, IsPrimary = l.IsPrimary }).ConfigureAwait(false);
        return new RestoreResult(addedNotes, addedDocs, skipped, contents.Settings);
    }

    private static string Safe(string name)
    {
        var safe = string.Concat(name.Select(c => char.IsControl(c) || "\\/:*?\"<>|".Contains(c) ? '-' : c)).Trim(' ', '.');
        return safe.Length == 0 ? "Untitled" : safe.Length > 80 ? safe[..80].TrimEnd() : safe;
    }

    private static string Unique(HashSet<string> used, string folder, string name, string ext)
    {
        var path = folder + name + ext;
        for (var i = 2; !used.Add(path); i++)
            path = $"{folder}{name} ({i}){ext}";
        return path;
    }
}
