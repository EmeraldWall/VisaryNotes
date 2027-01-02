using VisaryNotes.Core.Data;
using VisaryNotes.Core.Documents;

namespace VisaryNotes.Core.Tests;

public class PdfEditingTests
{
    private static readonly byte[] Review = Fixture.Bytes("review-lo.pdf");

    private static PdfSession Open(byte[] file) => PdfSession.Open(file, "a.pdf");

    [Fact]
    public void Words_are_written_where_they_were_put_and_the_file_itself_is_kept()
    {
        var made = PdfMarker.Apply(Review, [new PdfText(1, "1A3E8C", "Asha Verma\n2 January", 0.25, 0.5, 0.03), new PdfInk(1, "000000", [[0.1, 0.1, 0.2, 0.2]], 0.003)]);
        Assert.Equal(Review, made[..Review.Length]);
        using var pdf = Open(made);
        var words = pdf.Words(1);
        var asha = words.Single(w => w.Text == "Asha");
        Assert.InRange(asha.X, 0.245, 0.256);
        Assert.InRange(asha.Y, 0.495, 0.515);
        Assert.Contains(words, w => w.Text == "January");
        using var before = Open(Review);
        Assert.Equal(before.PageText(1).Length, pdf.PageText(1).Replace("Asha Verma", "").Replace("2 January", "").Trim().Length, 4.0);
    }

    [Fact]
    public void A_file_can_be_signed_again_and_again()
    {
        var file = Review;
        for (var i = 1; i <= 3; i++)
            file = PdfMarker.Apply(file, [new PdfText(1, "000000", $"Stamp{i}", 0.1, 0.1 * i, 0.03)]);
        using var pdf = Open(file);
        Assert.All(Enumerable.Range(1, 3), i => Assert.Contains($"Stamp{i}", pdf.PageText(1)));
    }

    [Fact]
    public void A_file_with_a_damaged_end_is_written_again_and_signed()
    {
        var damaged = Review[..^30];
        using var pdf = Open(PdfMarker.Apply(damaged, [new PdfText(1, "000000", "Signed", 0.1, 0.1, 0.03)]));
        Assert.Contains("Signed", pdf.PageText(1));
    }

    [Fact]
    public void A_protected_pdf_is_not_changed()
    {
        Assert.Contains("protected", Assert.Throws<EditRefusedException>(() => PdfMarker.Apply(Fixture.Bytes("locked.pdf"), [new PdfText(1, "000000", "x", 0, 0, 0.1)])).Message);
    }

    [Theory]
    [InlineData("Asha Verma, 2 January", true)]
    [InlineData("50 \u20AC \u2018ok\u2019", true)]
    [InlineData("\u0905\u0936\u093E", false)]
    [InlineData("\u20B9500", false)]
    public void Scripts_outside_the_pdf_alphabet_are_known(string text, bool has) => Assert.Equal(has, PdfMarker.HasLetters(text));

    [Fact]
    public void Pages_are_put_in_a_new_order_turned_and_joined_and_the_rest_is_gone()
    {
        var sample = Fixture.Bytes("sample.pdf");
        var made = PdfOrganizer.Build([Review, sample], [new PdfPagePick(1, 1), new PdfPagePick(0, 1, 90)]);
        using var pdf = Open(made);
        using var review = Open(Review);
        using var other = Open(sample);
        Assert.Equal(2, pdf.Pages.Count);
        Assert.Equal(other.PageText(1), pdf.PageText(1));
        Assert.Equal(review.Pages[0].HeightMm, pdf.Pages[1].WidthMm, 0.5);

        using var one = Open(PdfOrganizer.Build([made], [new PdfPagePick(0, 1)]));
        Assert.Single(one.Pages);
        Assert.True(PdfOrganizer.Build([made], [new PdfPagePick(0, 1)]).Length < made.Length);
    }

    [Fact]
    public void Joining_does_not_store_fonts_once_for_every_page()
    {
        using var review = Open(Review);
        var all = Enumerable.Range(1, review.Pages.Count).Select(n => new PdfPagePick(0, n)).ToList();
        Assert.InRange(PdfOrganizer.Build([Review], all).Length, 1, Review.Length * 1.5);
    }
}

public class ScanTests
{
    /// <summary>A white sheet with lines of print on a dark table, in a photo with a shadow across it.</summary>
    private static int[] Photo(int w, int h, (double X, double Y)[] sheet)
    {
        bool Inside(double x, double y)
        {
            for (var i = 0; i < 4; i++)
            {
                var (a, b) = (sheet[i], sheet[(i + 1) % 4]);
                if ((b.X - a.X) * (y - a.Y) - (b.Y - a.Y) * (x - a.X) < 0) return false;
            }
            return true;
        }
        var pixels = new int[w * h];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var shade = 1 - 0.35 * x / w;
                var on = Inside((x + 0.5) / w, (y + 0.5) / h);
                var print = on && y % 12 < 3 && x % 7 < 5;
                var v = (int)((print ? 45 : on ? 225 : 70) * shade);
                pixels[y * w + x] = unchecked((int)0xFF000000) | v << 16 | v << 8 | v;
            }
        return pixels;
    }

    [Fact]
    public void The_corners_of_a_sheet_on_a_table_are_found()
    {
        (double X, double Y)[] sheet = [(0.15, 0.12), (0.82, 0.18), (0.88, 0.9), (0.1, 0.85)];
        var found = Scan.Corners(Photo(180, 240, sheet).Select(p => (byte)Scan.Light(p)).ToArray(), 180, 240);
        for (var i = 0; i < 4; i++)
        {
            Assert.Equal(sheet[i].X, found[i].X, 0.03);
            Assert.Equal(sheet[i].Y, found[i].Y, 0.03);
        }
    }

    [Fact]
    public void Without_a_sheet_the_whole_photo_is_taken()
    {
        Assert.Equal((0.04, 0.04), Scan.Corners(Enumerable.Repeat((byte)120, 100 * 100).ToArray(), 100, 100)[0]);
        Assert.Equal((0.04, 0.04), Scan.Corners(Enumerable.Range(0, 100 * 100).Select(i => (byte)(i * 37)).ToArray(), 100, 100)[0]);
    }

    [Fact]
    public void Paper_becomes_white_and_print_stays_dark_in_light_and_shade()
    {
        var pixels = Photo(400, 400, [(0, 0), (1, 0), (1, 1), (0, 1)]);
        Scan.Clean(pixels, 400, 400, colour: false);
        foreach (var x in new[] { 20, 200, 385 })
        {
            Assert.True(Scan.Light(pixels[8 * 400 + x]) > 245);
            Assert.True(Scan.Light(pixels[1 * 400 + x / 7 * 7 + 2]) < 40);
        }
    }
}

public class MadeFileTests : IAsyncLifetime
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"vn-{Guid.NewGuid():N}.db3");
    private LibraryRepository _repo = null!;

    public Task InitializeAsync()
    {
        _repo = new LibraryRepository(_path);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await _repo.CloseAsync();
        File.Delete(_path);
    }

    [Fact]
    public async Task A_changed_copy_has_its_own_entry_with_the_highlights_and_later_changes_stay_in_it()
    {
        var first = await _repo.RecordOpenAsync("/a/1-Notice.docx", "Notice.docx", DocumentKind.Docx, addToLibrary: true);
        await _repo.AddHighlightAsync(first.Id, new Passage("gate pass"));

        var copy = await _repo.AddMadeAsync("/a/2-Notice (edited).docx", "Notice (edited).docx", DocumentKind.Docx, first.Id);
        Assert.NotEqual(first.Id, copy.Id);
        Assert.True(copy.Edited && copy.Named);
        Assert.Equal("gate pass", Assert.Single(await _repo.GetHighlightsAsync(copy.Id)).Text);
        Assert.Single(await _repo.GetHighlightsAsync(first.Id));

        await _repo.ReplaceFileAsync(copy.Id, "/a/3-Notice (edited).docx");
        var now = (await _repo.GetDocumentAsync(copy.Id))!;
        Assert.Equal("/a/3-Notice (edited).docx", now.Uri);
        Assert.Equal("Notice (edited).docx", now.DisplayName);
        Assert.Equal("/a/1-Notice.docx", (await _repo.GetDocumentAsync(first.Id))!.Uri);
    }
}
