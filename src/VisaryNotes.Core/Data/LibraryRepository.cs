using System.Text;
using SQLite;
using VisaryNotes.Core.Documents;
using VisaryNotes.Core.Rendering;
using static VisaryNotes.Core.Localization.L;

namespace VisaryNotes.Core.Data;

/// <summary>All Library storage: notes, opened documents, highlights and the links between them.</summary>
public sealed class LibraryRepository
{
    private static readonly TimeSpan TrashRetention = TimeSpan.FromDays(30);
    /// <summary>Text kept for search from one document. More than this is a book, found by its first part.</summary>
    public const int MaxIndexedChars = 2_000_000;
    private readonly SemaphoreSlim _opening = new(1);
    // Marks (category M) are part of a word in Hindi and many other scripts. The default tokenizer splits at them.
    private const string Tokenizer = "tokenize=\"unicode61 categories 'L* N* Co M*'\"";
    private const int SchemaVersion = 2;

    private readonly SQLiteAsyncConnection _db;
    private bool _ready;

    public LibraryRepository(string databasePath)
    {
        _db = new SQLiteAsyncConnection(databasePath, SQLiteOpenFlags.ReadWrite | SQLiteOpenFlags.Create | SQLiteOpenFlags.SharedCache);
    }

    public async Task InitAsync()
    {
        if (_ready)
            return;
        // The Library, a reminder and a file from another app can all ask at once when the app starts.
        await _opening.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!_ready)
                await PrepareAsync().ConfigureAwait(false);
        }
        finally
        {
            _opening.Release();
        }
    }

    private async Task PrepareAsync()
    {
        await _db.CreateTablesAsync<Note, DocumentEntry, Highlight, NoteLink>().ConfigureAwait(false);
        if (await _db.ExecuteScalarAsync<int>("PRAGMA user_version").ConfigureAwait(false) < SchemaVersion)
        {
            // The note index is only a copy, so a change to it is made by building it again.
            await _db.ExecuteAsync("DROP TABLE IF EXISTS note_search").ConfigureAwait(false);
            await _db.ExecuteAsync($"CREATE VIRTUAL TABLE note_search USING fts5(title, body, {Tokenizer})").ConfigureAwait(false);
            await _db.ExecuteAsync("INSERT INTO note_search(rowid, title, body) SELECT Id, Title, Body FROM notes WHERE DeletedAt IS NULL").ConfigureAwait(false);
            await _db.ExecuteAsync($"CREATE VIRTUAL TABLE IF NOT EXISTS doc_search USING fts5(title, body, {Tokenizer})").ConfigureAwait(false);
            // Columns added to an existing table start out empty, which no comparison matches.
            await _db.ExecuteAsync("UPDATE documents SET Indexed = 0, Named = 0 WHERE Indexed IS NULL").ConfigureAwait(false);
            await _db.ExecuteAsync("UPDATE highlights SET Page = 0 WHERE Page IS NULL").ConfigureAwait(false);
            await _db.ExecuteAsync($"PRAGMA user_version = {SchemaVersion}").ConfigureAwait(false);
        }
        await _db.ExecuteAsync("DELETE FROM notes WHERE DeletedAt IS NOT NULL AND DeletedAt < ?", DateTime.UtcNow - TrashRetention).ConfigureAwait(false);
        _ready = true;
    }

    // Notes

    public async Task<Note?> GetNoteAsync(int id)
    {
        await InitAsync().ConfigureAwait(false);
        return await _db.FindAsync<Note>(id).ConfigureAwait(false);
    }

    public async Task<Note> SaveNoteAsync(Note note)
    {
        await InitAsync().ConfigureAwait(false);
        note.Title = MarkdownRenderer.TitleOf(note.Body);
        note.UpdatedAt = DateTime.UtcNow;
        if (note.Id == 0)
            await _db.InsertAsync(note).ConfigureAwait(false);
        else
            await _db.UpdateAsync(note).ConfigureAwait(false);
        await _db.ExecuteAsync("DELETE FROM note_search WHERE rowid = ?", note.Id).ConfigureAwait(false);
        await _db.ExecuteAsync("INSERT INTO note_search(rowid, title, body) VALUES (?, ?, ?)", note.Id, note.Title, note.Body).ConfigureAwait(false);
        return note;
    }

    public async Task MoveToTrashAsync(int noteId)
    {
        var note = await _db.FindAsync<Note>(noteId).ConfigureAwait(false);
        if (note is null)
            return;
        note.DeletedAt = DateTime.UtcNow;
        await _db.UpdateAsync(note).ConfigureAwait(false);
        await _db.ExecuteAsync("DELETE FROM note_search WHERE rowid = ?", noteId).ConfigureAwait(false);
    }

    /// <summary>Permanently deletes a note in the Trash, with its search entry and links.</summary>
    public async Task DeleteForeverAsync(int noteId)
    {
        await InitAsync().ConfigureAwait(false);
        await _db.DeleteAsync<Note>(noteId).ConfigureAwait(false);
        await _db.ExecuteAsync("DELETE FROM note_search WHERE rowid = ?", noteId).ConfigureAwait(false);
        await _db.ExecuteAsync("DELETE FROM note_links WHERE NoteId = ?", noteId).ConfigureAwait(false);
    }

    /// <summary>Permanently deletes every note in the Trash. Returns how many were deleted.</summary>
    public async Task<int> EmptyTrashAsync()
    {
        await InitAsync().ConfigureAwait(false);
        var ids = (await _db.Table<Note>().Where(n => n.DeletedAt != null).ToListAsync().ConfigureAwait(false)).Select(n => n.Id).ToList();
        foreach (var id in ids)
            await DeleteForeverAsync(id).ConfigureAwait(false);
        return ids.Count;
    }

    /// <summary>
    /// Takes documents not opened since <paramref name="before"/> off the Library list. Like a single removal,
    /// highlights and quotes are kept. Returns the ids so the caller can offer Undo.
    /// </summary>
    public async Task<IReadOnlyList<int>> CleanUpDocumentsAsync(DateTime before)
    {
        await InitAsync().ConfigureAwait(false);
        var stale = await _db.Table<DocumentEntry>().Where(d => d.InLibrary && d.LastOpenedAt < before).ToListAsync().ConfigureAwait(false);
        foreach (var d in stale)
        {
            d.InLibrary = false;
            d.RemovedAt = DateTime.UtcNow;
            await _db.UpdateAsync(d).ConfigureAwait(false);
        }
        return stale.Select(d => d.Id).ToList();
    }

    private static string TrashLeft(DateTime deletedUtc)
    {
        var days = Math.Max(0, (int)Math.Ceiling((deletedUtc + TrashRetention - DateTime.UtcNow).TotalDays));
        return N(days, "1 day left", "{0} days left");
    }

    public async Task RestoreAsync(int noteId)
    {
        var note = await _db.FindAsync<Note>(noteId).ConfigureAwait(false);
        if (note is null)
            return;
        note.DeletedAt = null;
        await SaveNoteAsync(note).ConfigureAwait(false);
    }

    public async Task SetPinnedAsync(int noteId, bool pinned)
    {
        var note = await _db.FindAsync<Note>(noteId).ConfigureAwait(false);
        if (note is null)
            return;
        note.Pinned = pinned;
        await _db.UpdateAsync(note).ConfigureAwait(false);
    }

    /// <summary>Imports Markdown files, for example a Markor or Obsidian folder.</summary>
    public async Task<int> ImportMarkdownAsync(IEnumerable<(string FileName, string Text)> files)
    {
        var count = 0;
        foreach (var (name, text) in files)
        {
            var body = text.TrimStart().StartsWith('#') ? text : $"# {Path.GetFileNameWithoutExtension(name)}\n\n{text}";
            await SaveNoteAsync(new Note { Body = body }).ConfigureAwait(false);
            count++;
        }
        return count;
    }

    // Documents

    /// <summary>Records that a file was opened. A file opened before keeps the name the user gave it.</summary>
    public async Task<DocumentEntry> RecordOpenAsync(string uri, string displayName, DocumentKind kind, bool addToLibrary, string? source = null)
    {
        await InitAsync().ConfigureAwait(false);
        var entry = await _db.Table<DocumentEntry>().Where(d => d.Uri == uri).FirstOrDefaultAsync().ConfigureAwait(false);
        if (entry is null)
        {
            entry = new DocumentEntry
            {
                Uri = uri,
                DisplayName = displayName,
                Kind = kind,
                InLibrary = addToLibrary,
                Source = source,
                ViewMode = (int)LoadedDocument.FirstView(kind)
            };
            await _db.InsertAsync(entry).ConfigureAwait(false);
        }
        else
        {
            entry.LastOpenedAt = DateTime.UtcNow;
            entry.InLibrary |= addToLibrary;
            if (entry.InLibrary)
                entry.RemovedAt = null;
            entry.Source ??= source;
            await _db.UpdateAsync(entry).ConfigureAwait(false);
        }
        return entry;
    }

    /// <summary>Adds a file that was made in the app. Its name is the user's, so it is never replaced.</summary>
    /// <param name="from">The document it is a changed copy of. Highlights and the reading position go along.</param>
    public async Task<DocumentEntry> AddMadeAsync(string uri, string displayName, DocumentKind kind, int? from = null)
    {
        var entry = await RecordOpenAsync(uri, displayName, kind, addToLibrary: true).ConfigureAwait(false);
        (entry.DisplayName, entry.Named, entry.Edited) = (displayName, true, true);
        var source = from is { } id ? await GetDocumentAsync(id).ConfigureAwait(false) : null;
        if (source is not null)
            (entry.Progress, entry.ViewMode) = (source.Progress, source.ViewMode);
        await _db.UpdateAsync(entry).ConfigureAwait(false);
        if (source is not null && source.Id != entry.Id)
            foreach (var h in await _db.Table<Highlight>().Where(h => h.DocumentId == source.Id).ToListAsync().ConfigureAwait(false))
            {
                h.DocumentId = entry.Id;
                await _db.InsertAsync(h).ConfigureAwait(false);
            }
        return entry;
    }

    /// <summary>Gives an edited copy its new file. The text is read again for search.</summary>
    public async Task<DocumentEntry> ReplaceFileAsync(int documentId, string uri)
    {
        var entry = await GetDocumentAsync(documentId).ConfigureAwait(false) ?? throw new InvalidOperationException();
        (entry.Uri, entry.Indexed, entry.LastOpenedAt) = (uri, false, DateTime.UtcNow);
        await _db.UpdateAsync(entry).ConfigureAwait(false);
        return entry;
    }

    /// <summary>What a locked file is turns out when it is opened.</summary>
    public async Task SetKindAsync(int documentId, DocumentKind kind)
    {
        await InitAsync().ConfigureAwait(false);
        await _db.ExecuteAsync("UPDATE documents SET Kind = ?, ViewMode = ? WHERE Id = ?", (int)kind, (int)LoadedDocument.FirstView(kind), documentId).ConfigureAwait(false);
    }

    /// <summary>The document whose stored file has this fingerprint, however it was named when it arrived.</summary>
    public async Task<DocumentEntry?> DocumentByHashAsync(string hash)
    {
        await InitAsync().ConfigureAwait(false);
        return (await _db.QueryAsync<DocumentEntry>("SELECT * FROM documents WHERE instr(Uri, ?) > 0 ORDER BY InLibrary DESC, LastOpenedAt DESC LIMIT 1", $"/{hash}-").ConfigureAwait(false)).FirstOrDefault();
    }

    public async Task<DocumentEntry?> GetDocumentAsync(int id)
    {
        await InitAsync().ConfigureAwait(false);
        return await _db.FindAsync<DocumentEntry>(id).ConfigureAwait(false);
    }

    public async Task SaveToLibraryAsync(int documentId)
    {
        var d = await _db.FindAsync<DocumentEntry>(documentId).ConfigureAwait(false);
        if (d is null || d.InLibrary)
            return;
        d.InLibrary = true;
        d.RemovedAt = null;
        await _db.UpdateAsync(d).ConfigureAwait(false);
    }

    /// <summary>
    /// Puts a document's text in the search index and, when the file came with a name that says nothing, such as
    /// "DOC-20261226-WA0003.pdf", names it after its own title. Returns the name it now has.
    /// </summary>
    public async Task<string> IndexDocumentAsync(int documentId, string title, string text)
    {
        await InitAsync().ConfigureAwait(false);
        var d = await _db.FindAsync<DocumentEntry>(documentId).ConfigureAwait(false);
        if (d is null)
            return "";
        if (!d.Named && FileNames.Suggest(d.DisplayName, title, text) is { } better)
            d.DisplayName = better;
        if (text.Length > MaxIndexedChars)
            text = text[..MaxIndexedChars];
        await _db.ExecuteAsync("DELETE FROM doc_search WHERE rowid = ?", d.Id).ConfigureAwait(false);
        await _db.ExecuteAsync("INSERT INTO doc_search(rowid, title, body) VALUES (?, ?, ?)", d.Id, d.DisplayName, text).ConfigureAwait(false);
        await _db.ExecuteAsync("UPDATE documents SET Indexed = 1, DisplayName = ? WHERE Id = ? AND NOT Named", d.DisplayName, d.Id).ConfigureAwait(false);
        await _db.ExecuteAsync("UPDATE documents SET Indexed = 1 WHERE Id = ?", d.Id).ConfigureAwait(false);
        return d.DisplayName;
    }

    /// <summary>Library documents whose text is not searchable yet, newest first.</summary>
    public async Task<IReadOnlyList<DocumentEntry>> DocumentsToIndexAsync()
    {
        await InitAsync().ConfigureAwait(false);
        return await _db.Table<DocumentEntry>().Where(d => d.InLibrary && !d.Indexed).OrderByDescending(d => d.LastOpenedAt).ToListAsync().ConfigureAwait(false);
    }

    /// <summary>Documents that left the Library before a moment. Their files can be deleted to free space.</summary>
    public async Task<IReadOnlyList<DocumentEntry>> DocumentsRemovedBeforeAsync(DateTime before)
    {
        await InitAsync().ConfigureAwait(false);
        var gone = await _db.Table<DocumentEntry>().Where(d => !d.InLibrary).ToListAsync().ConfigureAwait(false);
        return gone.Where(d => d.RemovedAt is { } at && at < before).ToList();
    }

    /// <summary>Deletes the text kept for search once a document's file is gone. Opening the file again makes it searchable again.</summary>
    public async Task ForgetTextAsync(int documentId)
    {
        await InitAsync().ConfigureAwait(false);
        await _db.ExecuteAsync("DELETE FROM doc_search WHERE rowid = ?", documentId).ConfigureAwait(false);
        await _db.ExecuteAsync("UPDATE documents SET Indexed = 0 WHERE Id = ?", documentId).ConfigureAwait(false);
    }

    public async Task SetProgressAsync(int documentId, double progress, int viewMode)
    {
        await InitAsync().ConfigureAwait(false);
        // Only these two columns: the file may be getting its name from the background at the same moment.
        await _db.ExecuteAsync("UPDATE documents SET Progress = ?, ViewMode = ? WHERE Id = ?", Math.Clamp(progress, 0, 1), viewMode, documentId).ConfigureAwait(false);
    }

    /// <summary>The most recently opened Library document that was started and is not finished.</summary>
    public async Task<DocumentEntry?> GetContinueReadingAsync()
    {
        await InitAsync().ConfigureAwait(false);
        return await _db.Table<DocumentEntry>()
            .Where(d => d.InLibrary && d.Progress > 0 && d.Progress < 0.98)
            .OrderByDescending(d => d.LastOpenedAt)
            .FirstOrDefaultAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Takes a document off the Library list but keeps its highlights and note links, so Undo, or opening
    /// the same file again, brings everything back. Nothing the user made is deleted.
    /// </summary>
    public async Task RemoveFromLibraryAsync(int documentId)
    {
        await InitAsync().ConfigureAwait(false);
        var d = await _db.FindAsync<DocumentEntry>(documentId).ConfigureAwait(false);
        if (d is null || !d.InLibrary)
            return;
        d.InLibrary = false;
        d.RemovedAt = DateTime.UtcNow;
        await _db.UpdateAsync(d).ConfigureAwait(false);
    }

    // Highlights and the read, extract, write loop

    public async Task<IReadOnlyList<HighlightMark>> GetHighlightsAsync(int documentId)
    {
        await InitAsync().ConfigureAwait(false);
        var list = await _db.Table<Highlight>().Where(h => h.DocumentId == documentId).ToListAsync().ConfigureAwait(false);
        return list.Select(h => new HighlightMark(h.Id, h.Text, h.Before ?? "", h.After ?? "", h.Page)).ToList();
    }

    /// <summary>Marks a passage and returns its number, 0 when the passage is empty.</summary>
    public async Task<int> AddHighlightAsync(int documentId, Passage passage)
    {
        await InitAsync().ConfigureAwait(false);
        var clean = Normalise(passage.Text);
        if (clean.Length == 0)
            return 0;
        var highlight = new Highlight { DocumentId = documentId, Text = clean, Before = passage.Before, After = passage.After, Page = passage.Page };
        await _db.InsertAsync(highlight).ConfigureAwait(false);
        return highlight.Id;
    }

    /// <summary>Takes a highlight off. A quote made from it stays in its note. Returns it, for Undo.</summary>
    public async Task<Highlight?> RemoveHighlightAsync(int highlightId)
    {
        await InitAsync().ConfigureAwait(false);
        var highlight = await _db.FindAsync<Highlight>(highlightId).ConfigureAwait(false);
        if (highlight is not null)
            await _db.DeleteAsync(highlight).ConfigureAwait(false);
        return highlight;
    }

    /// <summary>Puts a removed highlight back under its old number, so links to it work again.</summary>
    public async Task RestoreHighlightAsync(Highlight highlight) =>
        await _db.InsertOrReplaceAsync(highlight).ConfigureAwait(false);

    public async Task<Note?> GetLinkedNoteAsync(int documentId)
    {
        await InitAsync().ConfigureAwait(false);
        var link = await _db.Table<NoteLink>().Where(l => l.DocumentId == documentId && l.IsPrimary).FirstOrDefaultAsync().ConfigureAwait(false);
        if (link is null)
            return null;
        var note = await _db.FindAsync<Note>(link.NoteId).ConfigureAwait(false);
        return note is { DeletedAt: null } ? note : null;
    }

    /// <summary>
    /// Quotes a passage into the document's primary linked note, creating the note on first use. The quote is a
    /// Markdown blockquote followed by a source line that links back to the passage.
    /// </summary>
    public async Task<Note> QuoteToNoteAsync(int documentId, string documentName, Passage passage)
    {
        var clean = Normalise(passage.Text);
        var highlight = await AddHighlightAsync(documentId, passage).ConfigureAwait(false);
        var note = await GetOrCreateLinkedNoteAsync(documentId, documentName).ConfigureAwait(false);

        var sb = new StringBuilder(note.Body.TrimEnd('\n'));
        sb.Append("\n\n");
        foreach (var line in clean.Split('\n'))
            sb.Append("> ").Append(line).Append('\n');
        var label = documentName.Replace("[", "(").Replace("]", ")") + (passage.Page > 0 ? $", p. {passage.Page}" : "");
        sb.Append("\n[").Append(label).Append("](").Append(DocumentLink.To(documentId, highlight)).Append(")\n");
        note.Body = sb.ToString();
        return await SaveNoteAsync(note).ConfigureAwait(false);
    }

    /// <summary>The document's primary linked note, created on first use.</summary>
    public async Task<Note> GetOrCreateLinkedNoteAsync(int documentId, string documentName)
    {
        var note = await GetLinkedNoteAsync(documentId).ConfigureAwait(false);
        if (note is not null)
            return note;
        note = await SaveNoteAsync(new Note { Body = $"# Notes on {Path.GetFileNameWithoutExtension(documentName)}\n" }).ConfigureAwait(false);
        await _db.InsertAsync(new NoteLink { NoteId = note.Id, DocumentId = documentId, IsPrimary = true }).ConfigureAwait(false);
        return note;
    }

    private static string Normalise(string text) => string.Join('\n', text.Replace("\r", "").Split('\n').Select(l => l.Trim())).Trim();

    // Library list and search

    public async Task<IReadOnlyList<LibraryItem>> GetLibraryAsync(LibraryFilter filter)
    {
        await InitAsync().ConfigureAwait(false);
        var items = new List<LibraryItem>();
        if (filter == LibraryFilter.Trash)
        {
            var deleted = await _db.Table<Note>().Where(n => n.DeletedAt != null).ToListAsync().ConfigureAwait(false);
            return deleted
                .OrderByDescending(n => n.DeletedAt)
                .Select(n => new LibraryItem(LibraryItemKind.Note, n.Id, n.Title, TrashLeft(n.DeletedAt!.Value), "MD", n.DeletedAt!.Value, false, false))
                .ToList();
        }
        if (filter == LibraryFilter.Tasks)
            return await GetTasksAsync().ConfigureAwait(false);
        var linkedNotes = (await _db.Table<NoteLink>().ToListAsync().ConfigureAwait(false));
        var linkedNoteIds = linkedNotes.Select(l => l.NoteId).ToHashSet();
        var linkedDocIds = linkedNotes.Select(l => l.DocumentId).ToHashSet();

        if (filter is LibraryFilter.All or LibraryFilter.Notes or LibraryFilter.Linked)
        {
            var notes = await _db.Table<Note>().Where(n => n.DeletedAt == null && !n.Archived).ToListAsync().ConfigureAwait(false);
            items.AddRange(notes
                .Where(n => filter != LibraryFilter.Linked || linkedNoteIds.Contains(n.Id))
                .Select(n => new LibraryItem(LibraryItemKind.Note, n.Id, n.Title, Snippet(n.Body), "MD", n.UpdatedAt, linkedNoteIds.Contains(n.Id), n.Pinned)));
        }
        if (filter is LibraryFilter.All or LibraryFilter.Documents or LibraryFilter.Linked)
        {
            var docs = await _db.Table<DocumentEntry>().Where(d => d.InLibrary).ToListAsync().ConfigureAwait(false);
            var counts = (await _db.Table<Highlight>().ToListAsync().ConfigureAwait(false))
                .GroupBy(h => h.DocumentId).ToDictionary(g => g.Key, g => g.Count());
            items.AddRange(docs
                .Where(d => filter != LibraryFilter.Linked || linkedDocIds.Contains(d.Id))
                .Select(d => new LibraryItem(LibraryItemKind.Document, d.Id, d.DisplayName,
                    DocSnippet(d, counts.GetValueOrDefault(d.Id), linkedDocIds.Contains(d.Id)),
                    DocumentLoader.Badge(d.Kind), d.LastOpenedAt, linkedDocIds.Contains(d.Id), false)));
        }
        return items.OrderByDescending(i => i.Pinned).ThenByDescending(i => i.UpdatedAt).ToList();
    }

    public async Task<IReadOnlyList<LibraryItem>> SearchAsync(string query)
    {
        await InitAsync().ConfigureAwait(false);
        var terms = FoundWords.Terms(query);
        if (terms.Count == 0)
            return await GetLibraryAsync(LibraryFilter.All).ConfigureAwait(false);

        // Each term is quoted so user input can never be parsed as FTS syntax, and prefix matched.
        var match = string.Join(" ", terms.Select(t => $"\"{t}\"*"));
        var inNotes = await _db.QueryAsync<SearchHit>(
            "SELECT rowid AS Id, snippet(note_search, 1, '', '', '\u2026', 14) AS Words FROM note_search WHERE note_search MATCH ? ORDER BY rank LIMIT 200", match).ConfigureAwait(false);
        var notes = new List<LibraryItem>();
        foreach (var hit in inNotes)
        {
            var n = await _db.FindAsync<Note>(hit.Id).ConfigureAwait(false);
            if (n is { DeletedAt: null })
                notes.Add(new LibraryItem(LibraryItemKind.Note, n.Id, n.Title, FoundWords.Near(FoundWords.Plain(hit.Words ?? ""), query), "MD", n.UpdatedAt, false, n.Pinned));
        }
        // Documents match by name or by any word inside them. A name match comes first; a match inside shows its words.
        var docs = await _db.Table<DocumentEntry>().Where(d => d.InLibrary).ToListAsync().ConfigureAwait(false);
        var byName = docs.Where(d => terms.All(t => d.DisplayName.Contains(t, StringComparison.OrdinalIgnoreCase))).ToList();
        var hits = await _db.QueryAsync<SearchHit>(
            "SELECT rowid AS Id, snippet(doc_search, 1, '', '', '\u2026', 14) AS Words FROM doc_search WHERE doc_search MATCH ? ORDER BY rank LIMIT 200", match).ConfigureAwait(false);
        var inside = hits.ToDictionary(h => h.Id, h => h.Words ?? "");
        var order = hits.Select((h, i) => (h.Id, i)).ToDictionary(x => x.Id, x => x.i);
        foreach (var d in byName.Concat(docs.Where(d => inside.ContainsKey(d.Id)).OrderBy(d => order[d.Id])).DistinctBy(d => d.Id))
        {
            var found = inside.TryGetValue(d.Id, out var words) && terms.Any(t => words.Contains(t, StringComparison.OrdinalIgnoreCase));
            notes.Add(new LibraryItem(LibraryItemKind.Document, d.Id, d.DisplayName,
                found ? FoundWords.Near(words!, query) : SizeText(d),
                DocumentLoader.Badge(d.Kind), d.LastOpenedAt, false, false, Find: found ? query.Trim() : null));
        }
        return notes;
    }

    public async Task<(int Notes, int Documents)> CountsAsync()
    {
        await InitAsync().ConfigureAwait(false);
        var n = await _db.Table<Note>().Where(x => x.DeletedAt == null && !x.Archived).CountAsync().ConfigureAwait(false);
        var d = await _db.Table<DocumentEntry>().Where(x => x.InLibrary).CountAsync().ConfigureAwait(false);
        return (n, d);
    }

    public Task CloseAsync() => _db.CloseAsync();

    // Tasks and reminders

    /// <summary>
    /// Live notes whose text holds a mark, such as "(@" for a reminder time. The database picks them out, so notes
    /// without tasks are never loaded: this runs after every save of a note that has a reminder.
    /// </summary>
    private async Task<List<Note>> NotesWithAsync(string mark) =>
        await _db.QueryAsync<Note>("SELECT * FROM notes WHERE DeletedAt IS NULL AND Archived = 0 AND instr(Body, ?) > 0", mark).ConfigureAwait(false);

    private sealed class SearchHit
    {
        public int Id { get; set; }
        public string? Words { get; set; }
    }

    /// <summary>Open tasks: timed ones first, soonest first, then the rest by their note's last change.</summary>
    public async Task<IReadOnlyList<LibraryItem>> GetTasksAsync()
    {
        await InitAsync().ConfigureAwait(false);
        var items = new List<LibraryItem>();
        foreach (var n in await NotesWithAsync("[ ]").ConfigureAwait(false))
            foreach (var t in NoteTasks.Parse(n.Body).Where(t => !t.Done))
                items.Add(new LibraryItem(LibraryItemKind.Task, n.Id, t.Text.Length > 0 ? t.Text : T("Untitled task"), n.Title, "",
                    n.UpdatedAt, false, false, t.Line, NoteTasks.ReminderAt(t), t.Done));
        return items
            .OrderBy(i => i.Due is null)
            .ThenBy(i => i.Due)
            .ThenByDescending(i => i.UpdatedAt)
            .ThenBy(i => i.TaskLine)
            .ToList();
    }

    public async Task<Note?> ToggleTaskAsync(int noteId, int line)
    {
        await InitAsync().ConfigureAwait(false);
        var note = await _db.FindAsync<Note>(noteId).ConfigureAwait(false);
        if (note is null)
            return null;
        note.Body = NoteTasks.Toggle(note.Body, line);
        return await SaveNoteAsync(note).ConfigureAwait(false);
    }

    public async Task<Note?> SetTaskDueAsync(int noteId, int line, DateTime? due, bool hasTime = true)
    {
        await InitAsync().ConfigureAwait(false);
        var note = await _db.FindAsync<Note>(noteId).ConfigureAwait(false);
        if (note is null)
            return null;
        note.Body = NoteTasks.SetDue(note.Body, line, due, hasTime);
        return await SaveNoteAsync(note).ConfigureAwait(false);
    }

    /// <summary>The note quick tasks are added to.</summary>
    public const string TasksNoteTitle = "Tasks";

    /// <summary>Adds a task to the note called Tasks, which is created on first use.</summary>
    public async Task<Note> AddTaskAsync(string text, DateTime? due)
    {
        await InitAsync().ConfigureAwait(false);
        var note = await _db.Table<Note>().Where(n => n.DeletedAt == null && !n.Archived && n.Title == TasksNoteTitle)
            .OrderByDescending(n => n.UpdatedAt)
            .FirstOrDefaultAsync().ConfigureAwait(false) ?? new Note { Body = $"# {TasksNoteTitle}\n" };
        var line = "- [ ] " + text.ReplaceLineEndings(" ").Trim() + (due is { } d ? " " + NoteTasks.Mark(d) : "");
        var body = note.Body.TrimEnd('\n');
        // Tasks follow straight after a list, or after one blank line below a heading or text.
        var last = body.Split('\n')[^1].TrimStart();
        note.Body = body + (last.StartsWith("- ", StringComparison.Ordinal) ? "\n" : "\n\n") + line + "\n";
        return await SaveNoteAsync(note).ConfigureAwait(false);
    }

    /// <summary>Open tasks whose reminder time falls in (after, until], in local time.</summary>
    public async Task<IReadOnlyList<TaskReminder>> RemindersBetweenAsync(DateTime after, DateTime until)
    {
        await InitAsync().ConfigureAwait(false);
        var list = new List<TaskReminder>();
        foreach (var n in await NotesWithAsync("(@").ConfigureAwait(false))
            foreach (var t in NoteTasks.Parse(n.Body))
                if (!t.Done && NoteTasks.ReminderAt(t) is { } at && at > after && at <= until)
                    list.Add(new TaskReminder(n.Id, n.Title, t.Line, t.Text, at));
        return list.OrderBy(r => r.At).ToList();
    }

    /// <summary>The soonest reminder after a moment, in local time, or null when none is set.</summary>
    public async Task<DateTime?> NextReminderAsync(DateTime after) =>
        (await RemindersBetweenAsync(after, DateTime.MaxValue).ConfigureAwait(false)).FirstOrDefault()?.At;

    // Renaming

    public async Task<Note?> RenameNoteAsync(int noteId, string title)
    {
        await InitAsync().ConfigureAwait(false);
        var note = await _db.FindAsync<Note>(noteId).ConfigureAwait(false);
        if (note is null || string.IsNullOrWhiteSpace(title))
            return note;
        note.Body = NoteTitles.Rename(note.Body, title);
        return await SaveNoteAsync(note).ConfigureAwait(false);
    }

    /// <summary>Renames the Library entry only; the file itself is never changed. The extension is kept.</summary>
    public async Task RenameDocumentAsync(int documentId, string name)
    {
        await InitAsync().ConfigureAwait(false);
        var doc = await _db.FindAsync<DocumentEntry>(documentId).ConfigureAwait(false);
        name = name.ReplaceLineEndings(" ").Trim();
        if (doc is null || name.Length == 0)
            return;
        var ext = Path.GetExtension(doc.DisplayName);
        if (ext.Length > 0 && !name.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
            name += ext;
        doc.DisplayName = name;
        doc.Named = true;
        await _db.UpdateAsync(doc).ConfigureAwait(false);
        await _db.ExecuteAsync("UPDATE doc_search SET title = ? WHERE rowid = ?", name, doc.Id).ConfigureAwait(false);
    }

    // Backup and restore (Backup.cs)

    internal async Task<(List<Note>, List<DocumentEntry>, List<Highlight>, List<NoteLink>)> ExportAllAsync()
    {
        await InitAsync().ConfigureAwait(false);
        var highlights = await _db.Table<Highlight>().ToListAsync().ConfigureAwait(false);
        var links = await _db.Table<NoteLink>().ToListAsync().ConfigureAwait(false);
        var needed = highlights.Select(h => h.DocumentId).Concat(links.Select(l => l.DocumentId)).ToHashSet();
        // Documents taken off the Library go along only when a highlight or a note still points to them.
        var documents = (await _db.Table<DocumentEntry>().ToListAsync().ConfigureAwait(false)).Where(d => d.InLibrary || needed.Contains(d.Id)).ToList();
        return (await _db.Table<Note>().ToListAsync().ConfigureAwait(false), documents, highlights, links);
    }

    /// <summary>Adds a document from a backup, or finds the one already here: files are stored under a name made from their contents.</summary>
    internal async Task<(int Id, bool Added)> RestoreDocumentAsync(DocumentEntry entry)
    {
        await InitAsync().ConfigureAwait(false);
        var here = await _db.Table<DocumentEntry>().Where(d => d.Uri == entry.Uri).FirstOrDefaultAsync().ConfigureAwait(false);
        if (here is not null)
        {
            if (entry.InLibrary && !here.InLibrary)
            {
                here.InLibrary = true;
                here.RemovedAt = null;
                await _db.UpdateAsync(here).ConfigureAwait(false);
            }
            return (here.Id, false);
        }
        entry.Id = 0;
        entry.Indexed = false;
        await _db.InsertAsync(entry).ConfigureAwait(false);
        return (entry.Id, true);
    }

    internal async Task<int> RestoreHighlightCopyAsync(Highlight highlight)
    {
        var same = await _db.Table<Highlight>().Where(h => h.DocumentId == highlight.DocumentId && h.Text == highlight.Text && h.Page == highlight.Page).ToListAsync().ConfigureAwait(false);
        if (same.FirstOrDefault(h => (h.Before ?? "") == (highlight.Before ?? "") && (h.After ?? "") == (highlight.After ?? "")) is { } here)
            return here.Id;
        highlight.Id = 0;
        await _db.InsertAsync(highlight).ConfigureAwait(false);
        return highlight.Id;
    }

    /// <summary>Adds a note from a backup with its own dates. A note that is already here word for word is not added again.</summary>
    internal async Task<(int Id, bool Added)> RestoreNoteAsync(Note note)
    {
        var same = await _db.Table<Note>().Where(n => n.Body == note.Body).FirstOrDefaultAsync().ConfigureAwait(false);
        if (same is not null)
            return (same.Id, false);
        note.Title = MarkdownRenderer.TitleOf(note.Body);
        await _db.InsertAsync(note).ConfigureAwait(false);
        if (note.DeletedAt is null)
            await _db.ExecuteAsync("INSERT INTO note_search(rowid, title, body) VALUES (?, ?, ?)", note.Id, note.Title, note.Body).ConfigureAwait(false);
        return (note.Id, true);
    }

    internal async Task RestoreLinkAsync(NoteLink link)
    {
        var here = await _db.Table<NoteLink>().Where(l => l.DocumentId == link.DocumentId).ToListAsync().ConfigureAwait(false);
        if (here.Any(l => l.NoteId == link.NoteId))
            return;
        link.IsPrimary &= here.All(l => !l.IsPrimary);
        await _db.InsertAsync(link).ConfigureAwait(false);
    }

    private static string Snippet(string body)
    {
        var lines = body.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).Skip(1);
        var first = lines.FirstOrDefault() ?? "";
        first = NoteTasks.WithoutTimes(first).TrimStart('#', '>', '-', '*', ' ').Replace("**", "").Replace("[ ]", "").Replace("[x]", "").Trim();
        return first.Length > 120 ? first[..120] : first;
    }

    private static string DocSnippet(DocumentEntry d, int highlights, bool linked)
    {
        var parts = new List<string>();
        if (!string.IsNullOrEmpty(d.Source))
            parts.Add(T("From {0}", d.Source));
        if (d.Progress > 0.01)
            parts.Add(T("{0}% read", Math.Round(d.Progress * 100)));
        if (highlights > 0)
            parts.Add(N(highlights, "1 highlight", "{0} highlights"));
        if (linked)
            parts.Add(T("linked note"));
        return parts.Count > 0 ? string.Join(", ", parts) : SizeText(d);
    }

    /// <summary>What there is to say about a file nobody has read or marked yet. Its type already shows beside its name.</summary>
    private static string SizeText(DocumentEntry d)
    {
        var file = new FileInfo(d.Uri);
        return file.Exists ? DocumentLoader.SizeText(file.Length) : "";
    }
}
