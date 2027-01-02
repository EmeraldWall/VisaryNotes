using System.IO.Compression;
using VisaryNotes.Core.Documents;
using VisaryNotes.Core.Rendering;
using VisaryNotes.Core.Theming;

namespace VisaryNotes.Core.Tests;

public class OfficePasswordTests
{
    private static LoadedDocument Open(string name, string? password = null) => DocumentLoader.Load(new MemoryStream(Fixture.Bytes(name)), name, null, password);

    [Fact]
    public void A_locked_word_file_opens_with_its_password_only()
    {
        Assert.Throws<PasswordNeededException>(() => Open("locked.docx"));
        Assert.Throws<PasswordNeededException>(() => Open("locked.docx", "Asha1990"));
        using var doc = Open("locked.docx", "asha1990");
        Assert.Equal(DocumentKind.Docx, doc.Kind);
        Assert.Contains("Salary letter for Asha Verma", doc.PlainText());
    }

    [Fact]
    public void A_workbook_that_excel_opens_without_asking_opens_here_too()
    {
        using var doc = Open("readonly.xlsx");
        Assert.Contains("Read only", doc.PlainText());
    }
}

public class WordEditingTests
{
    private static Document Read(byte[] file) => DocxReader.Read(new MemoryStream(file), "a.docx");

    private static IEnumerable<(int Source, string Text, IReadOnlyList<Run> Runs)> Paragraphs(IEnumerable<Block> blocks) => blocks.SelectMany(b => b switch
    {
        Paragraph { Source: { } s } p => [(s, p.Text, p.Runs)],
        Heading { Source: { } s } h => [(s, h.Text, h.Runs)],
        ListBlock l => l.Items.SelectMany(Paragraphs),
        TableBlock t => t.Rows.SelectMany(r => r).SelectMany(c => Paragraphs(c.Blocks)),
        _ => Enumerable.Empty<(int, string, IReadOnlyList<Run>)>()
    });

    private static byte[] Docx(string body) => DocxReaderTests.MinimalDocx(body);

    private static Document Edit(string body, params TextEdit[] edits) => Read(DocxEditor.Apply(Docx(body), edits));

    private const string Mixed = """<w:p><w:r><w:t xml:space="preserve">Dear </w:t></w:r><w:r><w:rPr><w:b/></w:rPr><w:t>Asha Verma</w:t></w:r><w:r><w:t>, your fee is due.</w:t></w:r></w:p><w:p><w:r><w:t>Second</w:t></w:r></w:p>""";

    [Fact]
    public void The_editor_and_the_reader_see_the_same_text()
    {
        var file = Fixture.Bytes("sample.docx");
        var all = Paragraphs(Read(file).Blocks).ToList();
        Assert.True(all.Count > 5);
        foreach (var (source, text, _) in all)
            Assert.Equal(text, DocxEditor.TextOf(file, source));
    }

    [Theory]
    [InlineData("Dear Asha Verma, your fee was paid.", "Asha Verma")]
    [InlineData("Dear Rohit Nair, your fee is due.", "Rohit Nair")]
    [InlineData("Dear Asha K Verma, your fee is due.", "Asha K Verma")]
    [InlineData("Asha Verma, your fee is due.", "Asha Verma")]
    public void Bold_words_stay_bold_when_the_text_around_them_or_in_them_changes(string text, string bold)
    {
        var first = Paragraphs(Edit(Mixed, new TextEdit(TextChange.Replace, 0, text)).Blocks).First();
        Assert.Equal(text, first.Text);
        Assert.Equal(bold, string.Concat(first.Runs.Where(r => r.Style.Bold).Select(r => r.Text)));
    }

    [Fact]
    public void Line_breaks_and_tabs_are_kept_and_can_be_typed()
    {
        const string body = """<w:p><w:r><w:t>Name</w:t><w:tab/><w:t>Asha</w:t><w:br/><w:t>Roll 4</w:t></w:r></w:p>""";
        Assert.Equal("Name\tAsha\nRoll 4", DocxEditor.TextOf(Docx(body), 0));
        foreach (var text in new[] { "Name\tAsha\nRoll 14", "Name Asha\nRoll 4", "Name\tAsha\nClass X\nRoll 4", "", "\n", "Name\tAsha", "x\tName\tAsha\nRoll 4" })
            Assert.Equal(text, string.Concat(Paragraphs(Edit(body, new TextEdit(TextChange.Replace, 0, text)).Blocks).Select(p => p.Text)));
    }

    [Fact]
    public void Random_changes_always_give_the_text_that_was_typed()
    {
        var random = new Random(4);
        var file = Fixture.Bytes("sample.docx");
        var places = Paragraphs(Read(file).Blocks).ToList();
        for (var i = 0; i < 150; i++)
        {
            var (source, text, _) = places[random.Next(places.Count)];
            var from = random.Next(text.Length + 1);
            var to = random.Next(from, Math.Min(text.Length, from + 12) + 1);
            var typed = text[..from] + new[] { "", "é", "नमस्ते", "two words", "a\tb", "😀" }[random.Next(6)] + text[to..];
            var after = Paragraphs(Read(DocxEditor.Apply(file, [new TextEdit(TextChange.Replace, source, typed)])).Blocks).ToDictionary(p => p.Source, p => p.Text);
            Assert.Equal(typed, after.GetValueOrDefault(source, ""));
            Assert.All(places.Where(p => p.Source != source), p => Assert.Equal(p.Text, after[p.Source]));
        }
    }

    [Fact]
    public void Paragraphs_are_added_and_deleted()
    {
        var doc = Edit(Mixed, new TextEdit(TextChange.AddBelow, 0, "Between"), new TextEdit(TextChange.Delete, 0));
        Assert.Equal(["Between", "Second"], Paragraphs(doc.Blocks).Select(p => p.Text));
        // A table cell must keep a paragraph, or Word calls the file damaged.
        var cell = Edit("<w:tbl><w:tr><w:tc><w:p><w:r><w:t>x</w:t></w:r></w:p></w:tc></w:tr></w:tbl>", new TextEdit(TextChange.Delete, 0));
        Assert.Single(Paragraphs(cell.Blocks));
    }

    [Fact]
    public void Everything_else_in_the_file_stays_as_it_was()
    {
        var file = Fixture.Bytes("sample.docx");
        var edited = DocxEditor.Apply(file, [new TextEdit(TextChange.Replace, 0, "New title")]);
        using var before = new ZipArchive(new MemoryStream(file));
        using var after = new ZipArchive(new MemoryStream(edited));
        Assert.Equal(before.Entries.Select(e => e.FullName), after.Entries.Select(e => e.FullName));
        Assert.All(before.Entries.Where(e => e.FullName != "word/document.xml"), e => Assert.Equal(e.Crc32, after.GetEntry(e.FullName)!.Crc32));
    }

    [Fact]
    public void The_page_names_each_paragraph_so_it_can_be_tapped()
    {
        var doc = Read(Docx(Mixed));
        var html = HtmlRenderer.Render(doc, ViewMode.Reading, new ReaderSettings(ThemeCatalog.Get("Daylight")));
        Assert.Contains("<p data-p=\"1\">Second</p>", html);
        Assert.Equal("<p data-p=\"1\">Second</p>", HtmlRenderer.Paragraph(doc, 1, ViewMode.Reading));
    }
}

public class LetterLookTests
{
    private const string Body = """<w:p><w:r><w:t xml:space="preserve">Pay </w:t></w:r><w:r><w:rPr><w:b/><w:color w:val="FF0000"/></w:rPr><w:t>Rs 500</w:t><w:tab/><w:t>today</w:t></w:r></w:p>""";

    private static string Shown(byte[] file, LetterLook look)
    {
        var doc = DocxReader.Read(new MemoryStream(file), "a.docx");
        var text = DocxEditor.TextOf(file, 0);
        return string.Concat(TextEditor.LooksOf(doc, 0, text.Length)!.Select((l, i) => (l & look) != 0 ? text[i] : '_'));
    }

    [Fact]
    public void Words_are_made_bold_italic_and_underlined_and_back()
    {
        var file = DocxReaderTests.MinimalDocx(Body);
        Assert.Equal("____Rs 500\ttoday", Shown(file, LetterLook.Bold));
        var done = DocxEditor.Apply(file, [new TextEdit(TextChange.Replace, 0, "Pay Rs 500\ttoday", [new(0, 3, LetterLook.Bold, true), new(7, 12, LetterLook.Bold, false), new(2, 6, LetterLook.Underline, true), new(0, 16, LetterLook.Italic, true)])]);
        Assert.Equal("Pay Rs 500\ttoday", DocxEditor.TextOf(done, 0));
        Assert.Equal("Pay_Rs _____oday", Shown(done, LetterLook.Bold));
        Assert.Equal("__y Rs__________", Shown(done, LetterLook.Underline));
        Assert.Equal("Pay Rs 500\ttoday", Shown(done, LetterLook.Italic));
    }

    [Fact]
    public void Word_gets_the_properties_of_a_run_in_the_order_it_asks_for()
    {
        var done = DocxEditor.Apply(DocxReaderTests.MinimalDocx(Body), [new TextEdit(TextChange.Replace, 0, "Pay Rs 500\ttoday", [new(4, 10, LetterLook.Underline, true), new(4, 10, LetterLook.Italic, true)])]);
        using var zip = new ZipArchive(new MemoryStream(done));
        Assert.Contains("<w:b /><w:i /><w:iCs /><w:color w:val=\"FF0000\" /><w:u w:val=\"single\" />", new StreamReader(zip.GetEntry("word/document.xml")!.Open()).ReadToEnd());
    }

    [Fact]
    public void Random_looks_are_shown_as_asked_and_leave_the_text_alone()
    {
        var random = new Random(7);
        foreach (var (kind, name) in new[] { (DocumentKind.Docx, "sample.docx"), (DocumentKind.Pptx, "lecture.pptx") })
        {
            var file = Fixture.Bytes(name);
            var doc = DocumentLoader.Load(new MemoryStream(file), name).Model!;
            var places = kind == DocumentKind.Docx
                ? doc.Blocks.Select(b => (b as Paragraph)?.Source ?? (b as Heading)?.Source).OfType<int>().ToList()
                : doc.Slides.SelectMany(s => s.Shapes).SelectMany(s => s.Text).Select(p => p.Source).OfType<int>().ToList();
            Assert.NotEmpty(places);
            for (var i = 0; i < 60; i++)
            {
                var place = places[random.Next(places.Count)];
                var text = TextEditor.TextOf(kind, file, place);
                if (TextEditor.LooksOf(doc, place, text.Length) is not { } now)
                    continue;
                var wanted = now.Select(l => random.Next(4) == 0 ? (LetterLook)random.Next(8) : l).ToArray();
                var done = TextEditor.Apply(kind, file, [new TextEdit(TextChange.Replace, place, text, TextEditor.Changes(now, wanted))]);
                Assert.Equal(text, TextEditor.TextOf(kind, done, place));
                Assert.Equal(wanted, TextEditor.LooksOf(DocumentLoader.Load(new MemoryStream(done), name).Model!, place, text.Length));
            }
        }
    }
}

public class SlideEditingTests
{
    private static readonly byte[] Lecture = Fixture.Bytes("lecture.pptx");

    private static List<(int Source, string Text)> All(byte[] file)
    {
        var all = new List<(int, string)>();
        foreach (var shape in DocumentLoader.Load(new MemoryStream(file), "a.pptx").Model!.Slides.SelectMany(s => s.Shapes))
        {
            all.AddRange(shape.Text.Where(p => p.Source is not null).Select(p => (p.Source!.Value, p.Text)));
            all.AddRange(shape.Table?.Rows.SelectMany(r => r).SelectMany(c => c.Blocks.OfType<Paragraph>()).Where(p => p.Source is not null).Select(p => (p.Source!.Value, p.Text)) ?? []);
        }
        return all;
    }

    [Fact]
    public void The_editor_and_the_reader_see_the_same_text()
    {
        var all = All(Lecture);
        Assert.True(all.Count > 10);
        Assert.Equal(all.Count, all.Select(p => p.Source).Distinct().Count());
        Assert.All(all, p => Assert.Equal(p.Text, PptxEditor.TextOf(Lecture, p.Source)));
    }

    [Fact]
    public void Random_changes_always_give_the_text_that_was_typed()
    {
        var random = new Random(5);
        var places = All(Lecture);
        for (var i = 0; i < 120; i++)
        {
            var (source, text) = places[random.Next(places.Count)];
            var from = random.Next(text.Length + 1);
            var to = random.Next(from, Math.Min(text.Length, from + 12) + 1);
            var typed = text[..from] + new[] { "", "é", "नमस्ते", "two words", "a\nb", "\n", "😀" }[random.Next(7)] + text[to..];
            var after = All(PptxEditor.Apply(Lecture, [new TextEdit(TextChange.Replace, source, typed)])).ToDictionary(p => p.Source, p => p.Text);
            // A box whose only text is gone is not shown any more.
            Assert.Equal(typed.Trim(), after.GetValueOrDefault(source, "").Trim());
            Assert.All(places.Where(p => p.Source != source && after.ContainsKey(p.Source)), p => Assert.Equal(p.Text, after[p.Source]));
        }
    }

    [Fact]
    public void Lines_are_added_and_deleted_on_their_slide_and_undone_by_leaving_the_step_out()
    {
        var doc = DocumentLoader.Load(new MemoryStream(Lecture), "a.pptx").Model!;
        var body = doc.Slides[1].Shapes.First(s => s.IsContent && !s.IsTitle && s.Text.Count > 2);
        var first = body.Text[0];
        var done = PptxEditor.Apply(Lecture, [new TextEdit(TextChange.AddBelow, first.Source!.Value, "Water"), new TextEdit(TextChange.Delete, first.Source.Value)]);
        var after = DocumentLoader.Load(new MemoryStream(done), "a.pptx").Model!;
        var changed = after.Slides[1].Shapes.First(s => s.IsContent && !s.IsTitle && s.Text.Count > 2).Text;
        Assert.Equal(body.Text.Count, changed.Count);
        Assert.Equal(("Water", first.Bullet, first.Runs[0].Style.FontSizePt), (changed[0].Text, changed[0].Bullet, changed[0].Runs[0].Style.FontSizePt));
        using var before = new ZipArchive(new MemoryStream(Lecture));
        using var now = new ZipArchive(new MemoryStream(done));
        Assert.Single(before.Entries, e => e.Crc32 != now.GetEntry(e.FullName)!.Crc32);
    }

    [Fact]
    public void Each_line_can_be_tapped_in_both_views()
    {
        using var doc = Fixture.Load("lecture.pptx");
        var place = doc.Model!.Slides[1].Shapes.First(s => s.IsTitle).Text[0].Source;
        Assert.Contains($"data-p=\"{place}\"", doc.PageHtml(2, ViewMode.Original));
        Assert.Contains($"data-p=\"{place}\"", doc.PageHtml(2, ViewMode.Reading));
    }
}

public class SheetEditingTests
{
    private static readonly byte[] Marks = Fixture.Bytes("marks.xlsx");

    private static Sheet Read(byte[] file, int sheet = 0) => XlsxReader.Read(new MemoryStream(file), "a.xlsx").Sheets[sheet];

    private static byte[] Book(string rows, string extra = "")
    {
        var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
        {
            void Add(string name, string text)
            {
                using var w = new StreamWriter(zip.CreateEntry(name).Open());
                w.Write(text);
            }
            const string main = "xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"";
            Add("[Content_Types].xml", "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Override PartName=\"/xl/calcChain.xml\" ContentType=\"x\"/></Types>");
            Add("_rels/.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/></Relationships>");
            Add("xl/_rels/workbook.xml.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet1.xml\"/><Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/calcChain\" Target=\"calcChain.xml\"/></Relationships>");
            Add("xl/calcChain.xml", $"<calcChain {main}><c r=\"B1\" i=\"1\"/></calcChain>");
            Add("xl/workbook.xml", $"<workbook {main} xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets><sheet name=\"S\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>");
            Add("xl/worksheets/sheet1.xml", $"<worksheet {main}><sheetData>{rows}</sheetData>{extra}</worksheet>");
        }
        return ms.ToArray();
    }

    private static string At(byte[] file, int row, int column) => Read(file).Rows.Single(r => r.Number == row).Cells.TryGetValue(column, out var c) ? c.Text : "";

    [Fact]
    public void A_changed_cell_changes_the_results_that_depend_on_it()
    {
        var file = Book("<row r=\"1\"><c r=\"A1\"><v>2</v></c><c r=\"B1\"><f>A1*3</f><v>6</v></c><c r=\"C1\"><f>B1+1</f><v>7</v></c><c r=\"D1\"><f>5+5</f><v>11</v></c></row>");
        var done = XlsxEditor.Apply(file, [new CellEdit(0, 1, 0, "4")]);
        Assert.Equal(["4", "12", "13", "11"], Enumerable.Range(0, 4).Select(c => At(done.File, 1, c)));
        Assert.Equal(0, done.Unknown);
        using var zip = new ZipArchive(new MemoryStream(done.File));
        Assert.Null(zip.GetEntry("xl/calcChain.xml"));
        Assert.DoesNotContain("calcChain", new StreamReader(zip.GetEntry("[Content_Types].xml")!.Open()).ReadToEnd());
    }

    [Fact]
    public void A_result_that_cannot_be_worked_out_is_not_shown_as_if_it_were_right()
    {
        var file = Book("<row r=\"1\"><c r=\"A1\"><v>2</v></c><c r=\"B1\"><f>BESSELI(A1,1)</f><v>1.59</v></c><c r=\"C1\"><f>B1+1</f><v>2.59</v></c><c r=\"D1\"><f>BESSELI(9,1)</f><v>1030.9</v></c></row>");
        var done = XlsxEditor.Apply(file, [new CellEdit(0, 1, 0, "4")]);
        Assert.Equal(["=BESSELI(A1,1)", "=B1+1", "1030.9"], Enumerable.Range(1, 3).Select(c => At(done.File, 1, c)));
        Assert.Equal(2, done.Unknown);
    }

    [Fact]
    public void Shared_formulas_keep_working_when_their_first_cell_is_replaced()
    {
        var file = Book("<row r=\"1\"><c r=\"A1\"><v>1</v></c><c r=\"B1\"><f t=\"shared\" ref=\"B1:B3\" si=\"0\">A1*$A$1</f><v>1</v></c></row><row r=\"2\"><c r=\"A2\"><v>2</v></c><c r=\"B2\"><f t=\"shared\" si=\"0\"/><v>2</v></c></row><row r=\"3\"><c r=\"A3\"><v>3</v></c><c r=\"B3\"><f t=\"shared\" si=\"0\"/><v>3</v></c></row>");
        Assert.Equal("=A3*$A$1", XlsxEditor.Typed(file, 0, 3, 1));
        var done = XlsxEditor.Apply(file, [new CellEdit(0, 1, 1, "total"), new CellEdit(0, 1, 0, "10")]);
        Assert.Equal(["total", "20", "30"], Enumerable.Range(1, 3).Select(r => At(done.File, r, 1)));
    }

    [Fact]
    public void A_running_balance_of_twenty_thousand_rows_is_worked_out()
    {
        var rows = string.Concat(Enumerable.Range(1, 20000).Select(r => $"<row r=\"{r}\"><c r=\"A{r}\"><v>1</v></c><c r=\"B{r}\"><f>{(r == 1 ? "A1" : $"B{r - 1}+A{r}")}</f><v>{r}</v></c></row>"));
        Assert.Equal("20004", At(XlsxEditor.Apply(Book(rows), [new CellEdit(0, 1, 0, "5")]).File, 20000, 1));
    }

    [Theory]
    [InlineData("1,25,000", "125000")]
    [InlineData("12.5%", "0.125")]
    [InlineData("-4", "-4")]
    [InlineData("0987654321", "0987654321")]
    [InlineData("1234567890123456", "1234567890123456")]
    [InlineData("12/03", "12/03")]
    [InlineData("true", "TRUE")]
    [InlineData(" two  spaces", " two  spaces")]
    [InlineData("=1+2*3", "7")]
    [InlineData("=SUM(A1:A2)/0", "#DIV/0!")]
    public void What_is_typed_becomes_what_it_looks_like(string typed, string shown) =>
        Assert.Equal(shown, At(XlsxEditor.Apply(Book("<row r=\"1\"><c r=\"A1\"><v>2</v></c></row>"), [new CellEdit(0, 5, 2, typed)]).File, 5, 2));

    [Fact]
    public void A_mistyped_formula_and_a_protected_sheet_are_refused_with_a_reason()
    {
        var open = Book("<row r=\"1\"><c r=\"A1\"><v>2</v></c></row>");
        Assert.Contains("brackets", Assert.Throws<EditRefusedException>(() => XlsxEditor.Apply(open, [new CellEdit(0, 1, 0, "=SUM(A2")])).Message);
        var locked = Book("<row r=\"1\"><c r=\"A1\"><v>2</v></c></row>", "<sheetProtection sheet=\"1\"/>");
        Assert.Contains("protected", Assert.Throws<EditRefusedException>(() => XlsxEditor.Apply(locked, [new CellEdit(0, 1, 0, "3")])).Message);
    }

    [Fact]
    public void A_formula_that_goes_in_a_circle_is_left_alone()
    {
        var file = Book("<row r=\"1\"><c r=\"A1\"><v>2</v></c></row>");
        Assert.True(XlsxEditor.Apply(file, [new CellEdit(0, 1, 1, "=C1+A1"), new CellEdit(0, 1, 2, "=B1")]).Unknown > 0);
    }

    [Fact]
    public void A_real_mark_list_opens_for_typing_with_room_below_and_keeps_its_heading()
    {
        var sheet = Read(Marks);
        var (rows, heading) = (sheet.Rows.Count, sheet.Header >= 0 ? sheet.Rows[sheet.Header].Number : -1);
        sheet.OpenForTyping();
        Assert.True(sheet.Rows.Count >= rows + 5);
        Assert.Equal(heading, sheet.Header >= 0 ? sheet.Rows[sheet.Header].Number : -1);
        Assert.Contains("data-c=\"0\"", SheetRenderer.Rows(sheet, sheet.Rows.Count - 1, sheet.Rows.Count, ViewMode.Original));
    }
}
