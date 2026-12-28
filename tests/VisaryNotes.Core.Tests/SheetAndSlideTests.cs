using System.Text;
using VisaryNotes.Core.Documents;
using VisaryNotes.Core.Rendering;
using VisaryNotes.Core.Theming;

namespace VisaryNotes.Core.Tests;

public class SheetTests
{
    private static readonly ReaderSettings Settings = new(ThemeCatalog.Get("Daylight"));

    [Fact]
    public void Excel_values_show_as_formatted_and_hidden_sheets_stay_hidden()
    {
        using var doc = Fixture.Load("marks.xlsx");
        Assert.Equal(["Term 1", "Timetable", "Empty"], doc.Model!.Sheets.Select(s => s.Name));
        var sheet = doc.Model.Sheets[0];
        Assert.Equal(1, sheet.Header);
        Assert.Equal((3, 2), (sheet.FrozenRows, sheet.FrozenColumns));
        Assert.Equal("Name", sheet.ColumnName(1));
        var first = sheet.Rows[2].Cells;
        Assert.Equal(("Asha Verma", "63.3%"), (first[1].Text, first[6].Text));
        Assert.Equal("C6EFCE", first[7].Fill);
        Assert.Equal(8, sheet.Rows[0].Cells[0].ColumnSpan);
        Assert.Empty(doc.Model.Sheets[2].Rows);
    }

    [Fact]
    public void Old_excel_files_read_the_same()
    {
        var sheet = Fixture.Load("salary-lo.xls").Model!.Sheets.Single();
        var row = sheet.Rows[11].Cells;
        Assert.Equal(["Pooja Joshi", "13-Nov-2016", "10,32,650", "₹ 12,500.50", "(15,000)"], Enumerable.Range(0, 5).Select(c => row[c].Text));
        Assert.Equal("31/12/2026 06:30 PM", row[6].Text);
    }

    [Fact]
    public void A_row_becomes_a_card_with_every_heading_and_value()
    {
        var sheet = Fixture.Load("marks.xlsx").Model!.Sheets[0];
        var card = SheetRenderer.Rows(sheet, 2, 3, ViewMode.Reading);
        Assert.Contains("<h3>Asha Verma</h3>", card);
        Assert.Contains("<dt>Percent</dt><dd>63.3%</dd>", card);
        Assert.Contains("background:#C6EFCE;color:#15181A", card);
    }

    [Theory]
    [InlineData("a,b\n1,2", 2, "2")]
    [InlineData("a;b\n1,5;2", 2, "2")]
    [InlineData("a\tb\n1\t2", 2, "2")]
    [InlineData("sep=|\na|b\n1|2", 2, "2")]
    [InlineData("a,b\r\n\"x, y\",\"say \"\"hi\"\"\"\r\n", 2, "say \"hi\"")]
    [InlineData("a,b\n\"two\nlines\",2", 2, "2")]
    public void Separated_text_finds_its_separator(string text, int columns, string last)
    {
        var sheet = CsvReader.Read(new MemoryStream(Encoding.UTF8.GetBytes(text)), "x.csv").Sheets.Single();
        Assert.Equal(columns, sheet.Columns.Count);
        Assert.Equal(last, sheet.Rows[1].Cells[1].Text);
    }

    [Fact]
    public void Find_names_the_sheet_and_the_row()
    {
        using var doc = Fixture.Load("marks.xlsx");
        var hits = doc.Find("sana shaikh").ToList();
        Assert.Equal(4, hits.Count);
        Assert.Equal((1, 6), (hits[0].Page, hits[0].Row));
        Assert.Equal(2, doc.Find("wednesday").Single().Page);
    }

    [Fact]
    public void The_page_starts_without_rows() =>
        Assert.DoesNotContain("Asha", Fixture.Load("marks.xlsx").Html(ViewMode.Original, Settings));
}

public class SlideTests
{
    [Fact]
    public void Slides_have_titles_lists_notes_and_no_hidden_slide()
    {
        using var doc = Fixture.Load("lecture.pptx");
        Assert.Equal("Photosynthesis", doc.Title);
        Assert.Equal(8, doc.PageCount);
        var blocks = doc.Model!.Slides[1].ToBlocks();
        Assert.Equal("What the leaf needs", ((Heading)blocks[0]).Text);
        var list = Assert.IsType<ListBlock>(blocks[1]);
        Assert.Equal(3, list.Items.Count);
        Assert.Equal(2, Assert.IsType<ListBlock>(list.Items[0][1]).Items.Count);
        Assert.IsType<Quote>(blocks[^1]);
        Assert.DoesNotContain("Not for students", doc.PlainText());
    }

    [Fact]
    public void A_slide_is_drawn_with_its_own_places_colours_and_pictures()
    {
        using var doc = Fixture.Load("lecture.pptx");
        var html = doc.PageHtml(3, ViewMode.Original);
        Assert.Contains("left:7.5%;top:26.67%;width:37.5%;height:26.67%", html);
        Assert.Contains("background:#00703C", html);
        Assert.Contains("data:image/png;base64,", html);
        Assert.Contains("transform:rotate(20deg)", html);
    }

    [Fact]
    public void A_chart_is_drawn_and_can_be_read_as_a_table()
    {
        using var doc = Fixture.Load("lecture.pptx");
        Assert.Contains("<svg viewBox", doc.PageHtml(5, ViewMode.Original));
        var table = doc.Model!.Slides[4].ToBlocks().OfType<TableBlock>().Single();
        Assert.Equal(["", "Rate"], table.Rows[0].Select(c => c.Blocks.OfType<Paragraph>().Single().Text));
        Assert.Equal(["High", "9"], table.Rows[3].Select(c => c.Blocks.OfType<Paragraph>().Single().Text));
    }

    [Fact]
    public void Old_powerpoint_files_give_their_text_slide_by_slide()
    {
        using var doc = Fixture.Load("lecture-lo.ppt");
        Assert.False(doc.HasOriginal);
        Assert.Equal("What the leaf needs", doc.Model!.Slides[1].Title);
        Assert.Contains("Green is reflected", doc.PlainText());
    }

    [Fact]
    public void Hindi_in_a_pdf_is_the_text_that_was_written_not_the_shapes_that_were_drawn()
    {
        using var doc = Fixture.Load("review-lo.pdf");
        Assert.StartsWith("तिमाही समीक्षा", doc.Pdf!.PageText(1));
        Assert.Equal((1, 0, 0), doc.Find("समीक्षा").First());
    }
}

public class WhatAFileIsTests
{
    [Theory]
    [InlineData("marks.xlsx", "scan0001", DocumentKind.Xlsx)]
    [InlineData("marks.xlsx", "marks.docx", DocumentKind.Xlsx)]
    [InlineData("lecture.pptx", "x.pdf", DocumentKind.Pptx)]
    [InlineData("lecture-lo.ppt", "x.doc", DocumentKind.Ppt)]
    [InlineData("salary-lo.xls", "x.bin", DocumentKind.Xls)]
    [InlineData("sample.doc", "x.xls", DocumentKind.Doc)]
    [InlineData("sample.pdf", "x", DocumentKind.Pdf)]
    public void The_contents_decide_and_not_the_name(string file, string name, DocumentKind kind) =>
        Assert.Equal(kind, DocumentLoader.Sniff(Fixture.Bytes(file), DocumentLoader.KindOf(name)));

    [Fact]
    public void A_file_of_another_kind_is_refused_in_plain_words()
    {
        var ex = Assert.Throws<UnsupportedDocumentException>(() => DocumentLoader.Load(new MemoryStream([0, 0, 0, 24, 0x66, 0x74, 0x79, 0x70, 0x6D, 0x70, 0x34, 0x32]), "video.mp4"));
        Assert.Contains("It opens Word, Excel, PowerPoint, PDF", ex.Message);
        Assert.Contains("empty", Assert.Throws<DocumentReadException>(() => DocumentLoader.Load(new MemoryStream(), "a.docx")).Message);
    }
}

public class LockedFileTests
{
    [Fact]
    public void A_protected_pdf_opens_with_its_password_only()
    {
        LoadedDocument Open(string? password) => DocumentLoader.Load(new MemoryStream(Fixture.Bytes("locked.pdf")), "locked.pdf", null, password);
        Assert.Throws<PasswordNeededException>(() => Open(null));
        Assert.Throws<PasswordNeededException>(() => Open("wrong"));
        using var doc = Open("asha1990");
        Assert.Contains("work from home", doc.PlainText());
    }
}
