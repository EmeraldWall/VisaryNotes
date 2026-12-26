using System.Text;
using SQLite;
using VisaryNotes.Core.Data;
using VisaryNotes.Core.Documents;
using VisaryNotes.Core.Rendering;

namespace VisaryNotes.Core.Tests;

public class EditHistoryTests
{
    private DateTime _now = new(2026, 1, 1);

    private EditHistory Type(string start, params string[] states)
    {
        var h = new EditHistory(start, () => _now);
        foreach (var s in states)
        {
            _now += TimeSpan.FromMilliseconds(200);
            h.Record(s);
        }
        return h;
    }

    [Fact]
    public void Typing_is_undone_a_word_at_a_time()
    {
        var h = Type("", "h", "he", "hey", "hey ", "hey y", "hey yo", "hey you");
        h.Undo();
        Assert.Equal("hey ", h.Text);
        h.Undo();
        Assert.Equal("", h.Text);
        Assert.False(h.CanUndo);
        h.Redo();
        h.Redo();
        Assert.Equal("hey you", h.Text);
        Assert.False(h.CanRedo);
    }

    [Fact]
    public void A_pause_a_new_line_and_a_seal_start_a_new_step()
    {
        var h = Type("", "a");
        _now += TimeSpan.FromSeconds(3);
        h.Record("ab");
        h.Record("ab\n");
        h.Seal();
        h.Record("ab\nc");
        Assert.Equal(["ab\n", "ab", "a", ""], Enumerable.Range(0, 4).Select(_ => { h.Undo(); return h.Text; }));
    }

    [Fact]
    public void A_keyboard_correction_belongs_to_the_word_and_deleting_groups()
    {
        var h = Type("say ", "say t", "say te", "say teh", "say the");
        h.Undo();
        Assert.Equal("say ", h.Text);
        var d = Type("word", "wor", "wo", "w");
        d.Undo();
        Assert.Equal("word", d.Text);
    }

    [Fact]
    public void Typing_after_an_undo_drops_redo_and_an_undo_is_not_recorded_again()
    {
        var h = Type("", "one", "one ", "one t", "one two");
        var change = h.Undo();
        Assert.Equal("one ", change!.Value.Apply("one two"));
        h.Record(h.Text);
        Assert.True(h.CanRedo);
        h.Record("one x");
        Assert.False(h.CanRedo);
    }

    [Fact]
    public void Any_run_of_changes_undoes_to_the_start_and_redoes_to_the_end()
    {
        var random = new Random(7);
        var text = "The quick brown fox\njumps over";
        var start = text;
        var h = new EditHistory(text, () => _now);
        for (var i = 0; i < 400; i++)
        {
            var at = random.Next(text.Length + 1);
            var cut = random.Next(Math.Min(4, text.Length - at) + 1);
            text = text[..at] + new string((char)('a' + random.Next(26)), random.Next(3)) + (random.Next(5) == 0 ? "\n" : "") + text[(at + cut)..];
            _now += TimeSpan.FromMilliseconds(random.Next(3000));
            h.Record(text);
        }
        while (h.CanUndo) h.Undo();
        Assert.Equal(start, h.Text);
        while (h.CanRedo) h.Redo();
        Assert.Equal(text, h.Text);
    }

    [Theory]
    [InlineData("", 0)]
    [InlineData("# Trip plan\n\n- [ ] Book **two** seats\n- [x] Pack", 6)]
    [InlineData("---\n> one-off don't\n", 2)]
    [InlineData("परीक्षा की तैयारी", 3)]
    public void Counts_words_and_not_marks(string text, int words) => Assert.Equal(words, TextCount.Words(text));
}

public class BackupTests : IAsyncLifetime
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"vn-{Guid.NewGuid():N}");
    private readonly List<LibraryRepository> _open = [];

    public Task InitializeAsync()
    {
        Directory.CreateDirectory(_dir);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        foreach (var r in _open)
            await r.CloseAsync();
        Directory.Delete(_dir, recursive: true);
    }

    private async Task<LibraryRepository> Phone(string name)
    {
        var repo = new LibraryRepository(Path.Combine(_dir, name + ".db3"));
        _open.Add(repo);
        await repo.InitAsync();
        return repo;
    }

    private Func<string, Stream, Task<string>> SaveTo(string phone) => async (name, stream) =>
    {
        using var ms = new MemoryStream();
        await stream.CopyToAsync(ms);
        var path = $"/{phone}/{Convert.ToHexString(ms.ToArray())[..8]}-{Path.GetExtension(name)}";
        return path;
    };

    [Fact]
    public async Task A_new_phone_gets_everything_and_the_links_still_lead_to_the_right_place()
    {
        var old = await Phone("old");
        await old.SaveNoteAsync(new Note { Body = "# Plain\n\ntext" });
        await old.SaveNoteAsync(new Note { Body = "# Plain\n\nanother with the same title" });
        var gone = await old.SaveNoteAsync(new Note { Body = "# Deleted" });
        await old.MoveToTrashAsync(gone.Id);
        var doc = await old.RecordOpenAsync("/old/one.pdf", "Lab: rules/2026.pdf", DocumentKind.Pdf, true, "Telegram");
        await old.SetProgressAsync(doc.Id, 0.5, 1);
        await old.QuoteToNoteAsync(doc.Id, doc.DisplayName, new Passage("Wear goggles", "Rule 1. ", " always", 2));
        var lost = await old.RecordOpenAsync("/old/lost.pdf", "Lost.pdf", DocumentKind.Pdf, true);

        using var file = new MemoryStream();
        await Backup.WriteAsync(old, file, d => d.Id == lost.Id ? null : new MemoryStream(Encoding.UTF8.GetBytes("%PDF-" + d.Id)), new Dictionary<string, string> { ["theme"] = "Dusk" });

        // The new phone is in use already, so the numbers there are different.
        var phone = await Phone("new");
        var other = await phone.RecordOpenAsync("/new/other.pdf", "Other.pdf", DocumentKind.Pdf, true);
        await phone.QuoteToNoteAsync(other.Id, "Other.pdf", new Passage("something else"));
        file.Position = 0;
        var result = await Backup.ReadAsync(phone, file, SaveTo("new"));
        Assert.Equal((4, 2, 0, "Dusk"), (result.Notes, result.Documents, result.Skipped, result.Settings["theme"]));

        var restored = Assert.Single(await phone.GetLibraryAsync(LibraryFilter.Documents), i => i.Title == "Lab: rules/2026.pdf");
        var mark = Assert.Single(await phone.GetHighlightsAsync(restored.Id));
        Assert.Equal(("Rule 1. ", 2), (mark.Before, mark.Page));
        var note = await phone.GetLinkedNoteAsync(restored.Id);
        Assert.Contains($"(visary-doc://{restored.Id}/{mark.Id})", note!.Body);
        Assert.Contains((await phone.GetLibraryAsync(LibraryFilter.Trash)), i => i.Title == "Deleted");
        Assert.Equal(2, (await phone.SearchAsync("plain")).Count);
        Assert.Equal(0.5, (await phone.GetDocumentAsync(restored.Id))!.Progress);

        // Restoring again changes nothing.
        var before = (await phone.GetLibraryAsync(LibraryFilter.All)).Count;
        file.Position = 0;
        var again = await Backup.ReadAsync(phone, file, SaveTo("new"));
        Assert.Equal((0, 0), (again.Notes, again.Documents - (await phone.DocumentsRemovedBeforeAsync(DateTime.MinValue)).Count));
        Assert.Equal(before, (await phone.GetLibraryAsync(LibraryFilter.All)).Count);
    }

    [Fact]
    public async Task Notes_in_the_backup_are_plain_markdown_files_anyone_can_open()
    {
        var repo = await Phone("p");
        await repo.SaveNoteAsync(new Note { Body = "# Shopping: week 1\n\n- milk" });
        using var file = new MemoryStream();
        await Backup.WriteAsync(repo, file, _ => null);
        using var zip = new System.IO.Compression.ZipArchive(file, System.IO.Compression.ZipArchiveMode.Read);
        using var reader = new StreamReader(zip.GetEntry("notes/Shopping- week 1.md")!.Open());
        Assert.Equal("# Shopping: week 1\n\n- milk", reader.ReadToEnd());
    }

    [Theory]
    [InlineData("not a zip")]
    [InlineData("")]
    public async Task Other_files_are_refused_with_a_plain_message(string content)
    {
        var repo = await Phone("q");
        await Assert.ThrowsAsync<DocumentReadException>(() => Backup.ReadAsync(repo, new MemoryStream(Encoding.UTF8.GetBytes(content)), SaveTo("q")));
    }
}

public class UpgradeTests
{
    /// <summary>The tables exactly as version 0.2.11 made them, with a little data in each.</summary>
    [Fact]
    public async Task A_library_from_0_2_11_opens_with_nothing_lost()
    {
        var path = Path.Combine(Path.GetTempPath(), $"vn-{Guid.NewGuid():N}.db3");
        using (var db = new SQLiteConnection(path))
        {
            foreach (var sql in new[]
            {
                "CREATE TABLE notes (Id integer primary key autoincrement not null, Title varchar, Body varchar, Pinned integer, Archived integer, CreatedAt bigint, UpdatedAt bigint, DeletedAt bigint)",
                "CREATE TABLE documents (Id integer primary key autoincrement not null, Uri varchar, DisplayName varchar, Kind integer, LastOpenedAt bigint, Progress float, ViewMode integer, InLibrary integer)",
                "CREATE UNIQUE INDEX documents_Uri on documents(Uri)",
                "CREATE TABLE highlights (Id integer primary key autoincrement not null, DocumentId integer, Text varchar, CreatedAt bigint)",
                "CREATE TABLE note_links (Id integer primary key autoincrement not null, NoteId integer, DocumentId integer, IsPrimary integer)",
                "CREATE VIRTUAL TABLE note_search USING fts5(title, body)",
                $"INSERT INTO notes VALUES (1,'Notes on a','# Notes on a\n\n> key\n\n[a.pdf](visary-doc://1)\n\n- [ ] Call (@2030-01-02 10:00)',1,0,{DateTime.UtcNow.Ticks},{DateTime.UtcNow.Ticks},NULL)",
                "INSERT INTO note_search(rowid,title,body) VALUES (1,'Notes on a','# Notes on a > key')",
                $"INSERT INTO documents VALUES (1,'/x/a.pdf','a.pdf',7,{DateTime.UtcNow.Ticks},0.3,0,1)",
                $"INSERT INTO highlights VALUES (1,1,'key',{DateTime.UtcNow.Ticks})",
                "INSERT INTO note_links VALUES (1,1,1,1)"
            })
                db.Execute(sql);
        }

        var repo = new LibraryRepository(path);
        Assert.Single(await repo.SearchAsync("key"));
        Assert.Equal("key", Assert.Single(await repo.GetHighlightsAsync(1)).Text);
        Assert.True((await repo.GetLinkedNoteAsync(1))!.Pinned);
        Assert.Equal(new DateTime(2030, 1, 2, 10, 0, 0), await repo.NextReminderAsync(new DateTime(2029, 1, 1)));
        Assert.Single(await repo.DocumentsToIndexAsync());
        await repo.CloseAsync();

        // Opening again does not build the index twice.
        repo = new LibraryRepository(path);
        Assert.Single(await repo.SearchAsync("key"));
        await repo.CloseAsync();
        File.Delete(path);
    }
}

public class ListTypingTests
{
    [Theory]
    [InlineData("- milk\n", "- milk\n- ")]
    [InlineData("a\n- [x] milk\n", "a\n- [x] milk\n- [ ] ")]
    [InlineData("  9. nine\n", "  9. nine\n  10. ")]
    [InlineData("> said\n", "> said\n> ")]
    [InlineData("- milk\n- \n", "- milk\n")]
    public void Enter_carries_a_list_on_or_ends_it(string text, string expected) =>
        Assert.Equal(expected, ListTyping.AfterNewLine(text, text.Length)!.Value.Apply(text));

    [Theory]
    [InlineData("plain\n")]
    [InlineData("-5 degrees\n")]
    [InlineData("")]
    public void Other_lines_are_left_alone(string text) => Assert.Null(ListTyping.AfterNewLine(text, text.Length));

    [Theory]
    [InlineData("call", "- [ ] ", "- [ ] call")]
    [InlineData("- call", "- [ ] ", "- [ ] call")]
    [InlineData("  * call", "- [ ] ", "  - [ ] call")]
    [InlineData("- [x] call", "- [ ] ", "call")]
    [InlineData("- [x] call", "- ", "- call")]
    [InlineData("# Title", "## ", "## Title")]
    [InlineData("## Title", "## ", "Title")]
    [InlineData("3. three", "> ", "> three")]
    [InlineData("-5 degrees", "- ", "- -5 degrees")]
    [InlineData("", "- ", "- ")]
    public void A_toolbar_button_changes_what_the_line_is(string line, string marker, string expected)
    {
        var text = "above\n" + line + "\nbelow";
        var at = 6 + line.Length;
        var (change, start, length) = ListTyping.Mark(text, at, 0, marker);
        Assert.Equal("above\n" + expected + "\nbelow", change.Apply(text));
        Assert.Equal((6 + expected.Length, 0), (start, length));
    }

    [Fact]
    public void A_toolbar_button_changes_every_selected_line()
    {
        const string text = "one\n\n- [x] two\nthree\nfour";
        var (change, start, length) = ListTyping.Mark(text, 1, 18, "- [ ] ");
        var after = change.Apply(text);
        Assert.Equal("- [ ] one\n\n- [x] two\n- [ ] three\nfour", after);
        Assert.Equal((7, 24), (start, length));
        Assert.Equal("one\n\ntwo\nthree\nfour", ListTyping.Mark(after, start, length, "- [ ] ").Change.Apply(after));
    }

    [Fact]
    public void A_note_shows_a_reminder_in_words_and_only_on_tasks()
    {
        var html = MarkdownRenderer.ToHtml("- [ ] Call **Sam** (@2026-12-27 09:00) soon\n- [x] Pay (@2026-12-28)\n\nMet (@2026-12-27 09:00)",
            sayTime: (at, hour) => $"<{at.Day}{(hour ? " " + at.Hour : "")}>");
        Assert.Contains("<strong>Sam</strong> <span class=\"due\">&lt;27 9&gt;</span> soon", html);
        Assert.Contains("Pay <span class=\"due\">&lt;28&gt;</span>", html);
        Assert.Contains("Met (@2026-12-27 09:00)", html);
    }
}
