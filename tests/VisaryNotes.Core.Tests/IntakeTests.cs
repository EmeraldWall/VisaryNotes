using VisaryNotes.Core.Data;
using VisaryNotes.Core.Documents;

namespace VisaryNotes.Core.Tests;

public class FileNameTests
{
    [Theory]
    [InlineData("DOC-20261226-WA0003.pdf", true)]
    [InlineData("IMG_20240115_101112.pdf", true)]
    [InlineData("document(3).docx", true)]
    [InlineData("9f8a7c1e-1234-4bcd-9e8f-0123456789ab.pdf", true)]
    [InlineData("1703587200123.xlsx", true)]
    [InlineData("AgADBQADq6cxG8a2vVd7K9.pdf", true)]
    [InlineData("Syllabus.pdf", false)]
    [InlineData("Unit 3 notes.pptx", false)]
    [InlineData("Invoice 2041.pdf", false)]
    [InlineData("Q3_Sales_Report_2026.xlsx", false)]
    [InlineData("Document review checklist.docx", false)]
    [InlineData("परीक्षा समय सारणी.pdf", false)]
    public void Spots_names_that_say_nothing(string name, bool code) => Assert.Equal(code, FileNames.IsCode(name));

    [Fact]
    public void Takes_the_documents_own_title_then_its_first_real_line()
    {
        Assert.Equal("Physics unit test.pdf", FileNames.Suggest("DOC-20261226-WA0003.pdf", "Physics unit test", "x"));
        Assert.Equal("Leave policy for 2026.pdf", FileNames.Suggest("DOC-1.pdf", "Microsoft Word - Document1", "\n12\n\nLeave policy for 2026\nAll staff"));
        Assert.Equal("परीक्षा समय सारणी.pdf", FileNames.Suggest("DOC-1.pdf", null, "परीक्षा समय सारणी\n"));
        Assert.Null(FileNames.Suggest("DOC-1.pdf", "Untitled", "1\n2\n3"));
        Assert.Null(FileNames.Suggest("Syllabus.pdf", "Something else", ""));
        Assert.True(FileNames.Suggest("DOC-1.pdf", string.Join(' ', Enumerable.Repeat("long", 60)), "")!.Length <= 84);
    }

    [Theory]
    [InlineData("com.whatsapp", null, "WhatsApp")]
    [InlineData("com.whatsapp.w4b", null, "WhatsApp Business")]
    [InlineData("com.android.systemui", "org.telegram.messenger.provider", "Telegram")]
    [InlineData(null, "com.google.android.gm.sapi", "Gmail")]
    [InlineData("com.whatsappfake", null, null)]
    [InlineData(null, null, null)]
    public void Names_the_app_a_file_came_from(string? package, string? authority, string? name) =>
        Assert.Equal(name, SourceApps.NameFor(package, authority));

    [Theory]
    [InlineData("visary-doc://12/34", 12, 34)]
    [InlineData("visary-doc://12/", 12, 0)]
    [InlineData("visary-doc://12", 12, 0)]
    public void Reads_new_and_old_source_links(string url, int doc, int highlight)
    {
        Assert.True(DocumentLink.TryParse(url, out var d, out var h));
        Assert.Equal((doc, highlight), (d, h));
        Assert.False(DocumentLink.TryParse("https://example.com/12", out _, out _));
    }
}

public class KeptFileTests : IAsyncLifetime
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"vn-{Guid.NewGuid():N}.db3");
    private LibraryRepository _repo = null!;

    public async Task InitializeAsync()
    {
        _repo = new LibraryRepository(_path);
        await _repo.InitAsync();
    }

    public async Task DisposeAsync()
    {
        await _repo.CloseAsync();
        File.Delete(_path);
    }

    private Task<DocumentEntry> Open(string name, DocumentKind kind = DocumentKind.Pdf) => _repo.RecordOpenAsync("/x/" + name, name, kind, true, "WhatsApp");

    [Fact]
    public async Task Text_inside_a_file_is_found_with_the_words_around_it()
    {
        var doc = await Open("DOC-20261226-WA0003.pdf");
        Assert.Single(await _repo.DocumentsToIndexAsync());
        var name = await _repo.IndexDocumentAsync(doc.Id, "Hostel rules", "Hostel rules\nThe gate closes at ten.\nVisitors must sign the register at reception.");
        Assert.Equal("Hostel rules.pdf", name);
        Assert.Empty(await _repo.DocumentsToIndexAsync());

        var hit = Assert.Single(await _repo.SearchAsync("visitors regist"));
        Assert.Equal((doc.Id, "Hostel rules.pdf", "visitors regist"), (hit.Id, hit.Title, hit.Find));
        Assert.Contains("Visitors must sign", hit.Snippet);
        Assert.Empty(await _repo.SearchAsync("canteen"));
        await _repo.RemoveFromLibraryAsync(doc.Id);
        Assert.Empty(await _repo.SearchAsync("visitors"));
    }

    [Fact]
    public async Task Hindi_words_are_found_whole_in_files_and_notes()
    {
        var doc = await Open("suchna.pdf");
        await _repo.IndexDocumentAsync(doc.Id, "", "विद्यार्थी परीक्षा केंद्र पर समय से पहुँचें");
        await _repo.SaveNoteAsync(new Note { Body = "# बैठक\n\nपरीक्षा की तैयारी" });
        Assert.Equal(2, (await _repo.SearchAsync("परीक्षा")).Count);
        Assert.Empty(await _repo.SearchAsync("परीक्षक"));
    }

    [Fact]
    public async Task A_name_the_user_chose_is_never_replaced()
    {
        var doc = await Open("DOC-20261226-WA0003.pdf");
        await _repo.RenameDocumentAsync(doc.Id, "My notes");
        await Open("DOC-20261226-WA0003.pdf");
        Assert.Equal("My notes.pdf", await _repo.IndexDocumentAsync(doc.Id, "Hostel rules", "Hostel rules"));
        var item = Assert.Single(await _repo.GetLibraryAsync(LibraryFilter.Documents));
        Assert.Equal("My notes.pdf", item.Title);
        Assert.StartsWith("From WhatsApp", item.Snippet);
    }

    [Fact]
    public async Task Removed_files_are_offered_for_deletion_only_after_a_while_and_reopening_keeps_them()
    {
        var doc = await Open("a.pdf");
        await _repo.RemoveFromLibraryAsync(doc.Id);
        Assert.Empty(await _repo.DocumentsRemovedBeforeAsync(DateTime.UtcNow.AddDays(-30)));
        Assert.Single(await _repo.DocumentsRemovedBeforeAsync(DateTime.UtcNow.AddMinutes(1)));
        await Open("a.pdf");
        Assert.Empty(await _repo.DocumentsRemovedBeforeAsync(DateTime.UtcNow.AddMinutes(1)));
    }

    [Fact]
    public async Task A_deleted_file_leaves_none_of_its_text_behind()
    {
        var doc = await Open("a.pdf");
        await _repo.IndexDocumentAsync(doc.Id, "", "the gate closes at ten");
        await _repo.RemoveFromLibraryAsync(doc.Id);
        await _repo.ForgetTextAsync(doc.Id);
        await Open("a.pdf");
        Assert.Empty(await _repo.SearchAsync("gate"));
        Assert.Single(await _repo.DocumentsToIndexAsync());
    }

    [Fact]
    public async Task A_quote_links_to_its_passage_and_a_removed_highlight_comes_back_under_the_same_number()
    {
        var doc = await Open("b.pdf");
        var note = await _repo.QuoteToNoteAsync(doc.Id, "b.pdf", new Passage("the form", "Send ", " to the office", 4));
        var mark = Assert.Single(await _repo.GetHighlightsAsync(doc.Id));
        Assert.Equal(("Send ", " to the office", 4), (mark.Before, mark.After, mark.Page));
        Assert.Contains($"[b.pdf, p. 4](visary-doc://{doc.Id}/{mark.Id})", note.Body);

        var removed = await _repo.RemoveHighlightAsync(mark.Id);
        Assert.Empty(await _repo.GetHighlightsAsync(doc.Id));
        await _repo.RestoreHighlightAsync(removed!);
        Assert.Equal(mark, Assert.Single(await _repo.GetHighlightsAsync(doc.Id)));
    }
}
