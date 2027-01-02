using System.Security.Cryptography;
using VisaryNotes.Core.Data;
using VisaryNotes.Core.Documents;
using static VisaryNotes.Core.Localization.L;

namespace VisaryNotes.App.Services;

/// <param name="Password">Set for a protected file. It is kept only while the document is open.</param>
public sealed record OpenedDocument(DocumentEntry Entry, LoadedDocument Document, string? Password);

/// <summary>A file on its way in from another app or the file picker.</summary>
public sealed record IncomingFile(string Name, string? MimeType, string? Source, Func<Task<Stream>> Open);

/// <summary>What became of a group of incoming files.</summary>
public sealed record ImportResult(IReadOnlyList<DocumentEntry> Added, IReadOnlyList<(string Name, string Reason)> Failed);

/// <summary>
/// Brings documents in and opens them. Every file that can be read is copied into the app's own storage and kept in the
/// Library, because the app that sent it may delete it or take back access at any time.
/// </summary>
public sealed class DocumentService
{
    /// <summary>What the file picker offers. Chat apps often say nothing better than octet-stream about a file.</summary>
    private static readonly string[] SupportedTypes = [
        "application/pdf", "application/msword", "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        "application/vnd.ms-excel", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        "application/vnd.ms-powerpoint", "application/vnd.openxmlformats-officedocument.presentationml.presentation",
        "application/vnd.oasis.opendocument.text", "application/rtf", "text/*", "application/octet-stream"
    ];

    private static readonly string[] NoteTypes = ["text/*", "application/octet-stream"];

    private static readonly string[] BackupTypes = ["application/zip", "application/x-zip-compressed", "application/octet-stream"];

    private readonly LibraryRepository _repo;
    private readonly SettingsService _settings;
    private readonly string _folder = Path.Combine(FileSystem.AppDataDirectory, "documents");
    private readonly SemaphoreSlim _background = new(1);
    // The document just imported, so the reader that opens next does not read the file a second time.
    private OpenedDocument? _justImported;

    public DocumentService(LibraryRepository repo, SettingsService settings)
    {
        _repo = repo;
        _settings = settings;
        Directory.CreateDirectory(_folder);
    }

    /// <summary>Raised on the main thread when the list of documents or a name in it changed.</summary>
    public event Action? Changed;

    public Task<IReadOnlyList<IncomingFile>> PickAsync() => PickAsync(SupportedTypes, several: true);

    public Task<IReadOnlyList<IncomingFile>> PickAsync(string[] types) => PickAsync(types, several: true);

    private static Task<IReadOnlyList<IncomingFile>> PickAsync(string[] types, bool several) =>
#if ANDROID
        Platforms.Android.PhoneFiles.OpenAsync(types, several);
#else
        Task.FromResult<IReadOnlyList<IncomingFile>>([]);
#endif

    /// <summary>Takes in files one after another. One that cannot be read does not stop the rest.</summary>
    public async Task<ImportResult> ImportAsync(IReadOnlyList<IncomingFile> files)
    {
        var added = new List<DocumentEntry>();
        var failed = new List<(string, string)>();
        foreach (var file in files)
        {
            try
            {
                added.Add(await Task.Run(() => ImportAsync(file, keepOpen: files.Count == 1)));
                // Several files show up in the list one by one.
                RaiseChanged();
            }
            catch (Exception ex)
            {
                failed.Add((file.Name, Reason(ex)));
            }
        }
        if (added.Count > 0)
            StartBackgroundWork();
        return new ImportResult(added, failed);
    }

    /// <summary>What went wrong, in words the reader's own messages use. System errors are not shown as they are.</summary>
    public static string Reason(Exception ex) => ex switch
    {
        DocumentReadException or EditRefusedException => ex.Message,
        IOException when ex.Message.Contains("ENOSPC", StringComparison.Ordinal) => T("There is no space left on this phone."),
        OutOfMemoryException => T("This file is too large to open on a phone."),
        _ => T("The file could not be read. Try saving it to the phone first, then open it from there.")
    };

    private async Task<DocumentEntry> ImportAsync(IncomingFile file, bool keepOpen)
    {
        byte[] bytes;
        await using (var stream = await file.Open())
            bytes = ReadLimits.ReadAll(stream);

        LoadedDocument? doc = null;
        var kind = DocumentKind.Pdf;
        try
        {
            doc = DocumentLoader.Load(new MemoryStream(bytes), file.Name, file.MimeType);
            kind = doc.Kind;
        }
        catch (PasswordNeededException)
        {
            // Kept like any other; the reader asks for the password.
            kind = DocumentLoader.Sniff(bytes, DocumentLoader.KindOf(file.Name, file.MimeType));
        }

        var hash = Convert.ToHexString(SHA256.HashData(bytes))[..16].ToLowerInvariant();
        var known = await _repo.DocumentByHashAsync(hash);
        var name = known?.DisplayName ?? DocumentLoader.WithExtension(SafeFileName(file.Name, T("Document")), kind);
        var path = known?.Uri ?? Path.Combine(_folder, $"{hash}-{Shorten(name)}");
        await StoreAsync(path, new MemoryStream(bytes));
        if (known is null && doc is not null)
            name = FileNames.Suggest(name, doc.Title, doc.PlainText(most: 2000)) ?? name;

        var entry = await _repo.RecordOpenAsync(path, name, kind, addToLibrary: true, file.Source);
        if (doc is not null && keepOpen)
        {
            _justImported?.Document.Dispose();
            _justImported = new OpenedDocument(entry, doc, null);
        }
        else
        {
            doc?.Dispose();
        }
        return entry;
    }

    /// <summary>Written under another name first, so a phone that dies halfway never leaves half a file behind.</summary>
    private static async Task StoreAsync(string path, Stream content)
    {
        if (File.Exists(path))
            return;
        await using (var target = File.Create(path + ".part"))
            await content.CopyToAsync(target);
        File.Move(path + ".part", path);
    }

    /// <summary>Android allows 255 bytes in a file name, which 85 letters of Hindi fill.</summary>
    private static string Shorten(string name)
    {
        var ext = Path.GetExtension(name);
        var stem = Path.GetFileNameWithoutExtension(name);
        return (stem.Length > 60 ? stem[..60].TrimEnd() : stem) + (ext.Length > 12 ? "" : ext);
    }

    /// <summary>
    /// Opens a document from the Library. Null when its file is no longer on the phone. A file that needs a password
    /// throws a PasswordNeededException until the right one is given.
    /// </summary>
    public async Task<OpenedDocument?> OpenAsync(int documentId, string? password = null)
    {
        var recent = Interlocked.Exchange(ref _justImported, null);
        if (recent?.Entry.Id == documentId)
            return recent;
        recent?.Document.Dispose();
        var entry = await _repo.GetDocumentAsync(documentId);
        if (entry is null || !File.Exists(entry.Uri))
            return null;
        var doc = await Task.Run(() => Load(entry, password));
        if (entry.Kind == DocumentKind.Locked)
            await _repo.SetKindAsync(entry.Id, doc.Kind);
        entry = await _repo.RecordOpenAsync(entry.Uri, entry.DisplayName, entry.Kind, entry.InLibrary);
        return new OpenedDocument(entry, doc, password);
    }

    // Files made or changed in the app

    /// <summary>
    /// Keeps a changed document. The file that was received stays as it is: the first change makes a copy of its own
    /// in the Library, and later ones go into that copy.
    /// </summary>
    public async Task<DocumentEntry> SaveEditedAsync(DocumentEntry entry, byte[] bytes)
    {
        var name = DocumentLoader.WithExtension(entry.DisplayName, entry.Kind);
        if (!entry.Edited)
            return await AddMadeAsync(T("{0} (edited)", Path.GetFileNameWithoutExtension(name)) + Path.GetExtension(name), bytes, entry.Kind, entry.Id);
        var path = PathFor(bytes, name);
        if (path == entry.Uri)
            return entry;
        await StoreAsync(path, new MemoryStream(bytes));
        var old = entry.Uri;
        var saved = await _repo.ReplaceFileAsync(entry.Id, path);
        File.Delete(old);
        AfterSaving();
        return saved;
    }

    /// <summary>Puts a file made here into the Library.</summary>
    public async Task<DocumentEntry> AddMadeAsync(string name, byte[] bytes, DocumentKind kind, int? from = null)
    {
        var path = PathFor(bytes, name);
        await StoreAsync(path, new MemoryStream(bytes));
        var made = await _repo.AddMadeAsync(path, name, kind, from);
        AfterSaving();
        return made;
    }

    private string PathFor(byte[] bytes, string name) =>
        Path.Combine(_folder, $"{Convert.ToHexString(SHA256.HashData(bytes))[..16].ToLowerInvariant()}-{Shorten(SafeFileName(name, T("Document")))}");

    private void AfterSaving()
    {
        RaiseChanged();
        StartBackgroundWork();
    }

    private static LoadedDocument Load(DocumentEntry entry, string? password = null)
    {
        using var file = File.OpenRead(entry.Uri);
        return DocumentLoader.Load(file, entry.DisplayName, null, password);
    }

    // Work that can wait: making files searchable and clearing out removed ones

    /// <summary>
    /// Runs a few seconds after the app or a document opens, one file at a time and below everything else, so it is
    /// never felt while reading.
    /// </summary>
    public void StartBackgroundWork()
    {
        var worker = new Thread(() => WorkAsync().GetAwaiter().GetResult()) { IsBackground = true, Priority = ThreadPriority.Lowest, Name = "Library" };
        worker.Start();
    }

    private async Task WorkAsync()
    {
        Thread.Sleep(4000);
        if (!_background.Wait(0))
            return;
        try
        {
            foreach (var entry in await _repo.DocumentsToIndexAsync().ConfigureAwait(false))
            {
                var (title, text) = ("", "");
                try
                {
                    using var doc = Load(entry);
                    (title, text) = (doc.Title, doc.PlainText(most: LibraryRepository.MaxIndexedChars));
                }
                catch (Exception ex) when (ex is DocumentReadException or IOException or OutOfMemoryException)
                {
                    // Protected or missing. It is found by its name only, and not tried again at every start.
                }
                if (await _repo.IndexDocumentAsync(entry.Id, title, text).ConfigureAwait(false) != entry.DisplayName)
                    RaiseChanged();
                Thread.Sleep(200);
            }
            // The entry stays, so highlights and quotes made from the document keep its name.
            foreach (var entry in await _repo.DocumentsRemovedBeforeAsync(DateTime.UtcNow.AddDays(-30)).ConfigureAwait(false))
            {
                if (entry.Uri.StartsWith(_folder, StringComparison.Ordinal))
                    File.Delete(entry.Uri);
                await _repo.ForgetTextAsync(entry.Id).ConfigureAwait(false);
            }
        }
        catch (Exception)
        {
            // Nothing here is needed to read or write. It is tried again at the next start.
        }
        finally
        {
            _background.Release();
        }
    }

    private void RaiseChanged() => MainThread.BeginInvokeOnMainThread(() => Changed?.Invoke());

    /// <summary>Bytes the documents take on the phone.</summary>
    public Task<long> StorageAsync() => Task.Run(() => new DirectoryInfo(_folder).EnumerateFiles().Sum(f => f.Length));

    // Notes from other apps

    /// <summary>Adds Markdown files as notes. Returns how many, or null when nothing was picked.</summary>
    public async Task<int?> ImportMarkdownAsync()
    {
        var picked = await PickAsync(NoteTypes, several: true);
        if (picked.Count == 0)
            return null;
        var files = new List<(string, string)>();
        foreach (var r in picked.Where(r => DocumentLoader.KindOf(r.Name) is DocumentKind.Markdown or DocumentKind.PlainText))
        {
            await using var s = await r.Open();
            files.Add((r.Name, PlainTextReader.Decode(ReadLimits.ReadAll(s)).Text));
        }
        return files.Count == 0 ? 0 : await _repo.ImportMarkdownAsync(files);
    }

    public static string ImportedText(int count) => count == 0 ? T("None of these files is a Markdown or text file") : N(count, "Imported 1 note", "Imported {0} notes");

    /// <summary>A name with the characters files cannot hold removed, or the fallback when nothing is left.</summary>
    public static string SafeFileName(string name, string fallback)
    {
        var safe = string.Concat(name.Where(c => !char.IsControl(c) && !"\\/:*?\"<>|".Contains(c))).Trim();
        return safe.Length > 0 ? safe : fallback;
    }

    /// <summary>
    /// Shares a copy that carries the name people see; the Library's own files have longer names. Copies stay for a day,
    /// as the app that gets one may read it later.
    /// </summary>
    public static async Task ShareAsync(string name, Func<Stream, Task> write)
    {
        var folder = Path.Combine(FileSystem.CacheDirectory, "shared");
        var path = Path.Combine(folder, Guid.NewGuid().ToString("N"), Shorten(SafeFileName(name, T("Document"))));
        await Task.Run(async () =>
        {
            Directory.CreateDirectory(folder);
            foreach (var old in new DirectoryInfo(folder).GetDirectories().Where(d => d.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-1)))
                old.Delete(true);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await using var copy = File.Create(path);
            await write(copy);
        });
#if ANDROID
        Platforms.Android.PhoneFiles.Send(path, name);
#endif
    }

    public static Task ShareAsync(DocumentEntry doc) => ShareAsync(DocumentLoader.WithExtension(doc.DisplayName, doc.Kind), async copy =>
    {
        await using var file = File.OpenRead(doc.Uri);
        await file.CopyToAsync(copy);
    });

    // Backup

    /// <summary>Writes the whole Library to a file the user chooses. False when they cancelled.</summary>
    public async Task<bool> BackUpAsync()
    {
#if ANDROID
        await using var target = await Platforms.Android.PhoneFiles.CreateAsync($"VisaryNotes {DateTime.Now:yyyy-MM-dd}.zip", "application/zip");
        if (target is null)
            return false;
        await Task.Run(() => Backup.WriteAsync(_repo, target, d => File.Exists(d.Uri) ? File.OpenRead(d.Uri) : null, _settings.Export()));
        return true;
#else
        return await Task.FromResult(false);
#endif
    }

    /// <summary>Adds what a backup holds to this phone. Null when nothing was picked.</summary>
    public async Task<RestoreResult?> RestoreAsync()
    {
        if (await PickAsync(BackupTypes, several: false) is not [var picked, ..])
            return null;
        // Reading a .zip jumps about in it, which a file held by another app may not allow.
        var copy = Path.Combine(FileSystem.CacheDirectory, "restore.zip");
        try
        {
            return await Task.Run(async () =>
            {
                await using (var source = await picked.Open())
                await using (var target = File.Create(copy))
                    await source.CopyToAsync(target);
                await using var file = File.OpenRead(copy);
                var result = await Backup.ReadAsync(_repo, file, SaveRestoredAsync);
                _settings.Import(result.Settings);
                return result;
            });
        }
        finally
        {
            File.Delete(copy);
            RaiseChanged();
            StartBackgroundWork();
        }
    }

    private async Task<string> SaveRestoredAsync(string name, Stream content)
    {
        var temporary = Path.Combine(FileSystem.CacheDirectory, "restored.tmp");
        string hash;
        await using (var file = File.Create(temporary))
        {
            await content.CopyToAsync(file);
            file.Position = 0;
            hash = Convert.ToHexString(await SHA256.HashDataAsync(file))[..16].ToLowerInvariant();
        }
        var path = (await _repo.DocumentByHashAsync(hash))?.Uri ?? Path.Combine(_folder, $"{hash}-{Shorten(SafeFileName(name, "Document"))}");
        if (File.Exists(path))
            File.Delete(temporary);
        else
            File.Move(temporary, path);
        return path;
    }
}
