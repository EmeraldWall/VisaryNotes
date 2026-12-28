using VisaryNotes.Core.Data;
using VisaryNotes.Core.Documents;
using VisaryNotes.Core.Rendering;

namespace VisaryNotes.Core.Tests;

public class TitleTests
{
    [Theory]
    [InlineData("Leave form\n", "# Leave form\n")]
    [InlineData("आवेदन\nपहली पंक्ति", "# आवेदन\nपहली पंक्ति")]
    public void The_first_line_of_a_new_note_becomes_its_heading(string text, string expected) =>
        Assert.Equal(expected, ListTyping.TitleLine(text)!.Value.Apply(text));

    [Theory]
    [InlineData("\nLater")]
    [InlineData("# Already one\n")]
    [InlineData("- [ ] Milk\n")]
    [InlineData("- Milk\n")]
    [InlineData("1. First\n")]
    [InlineData("> Said\n")]
    [InlineData("[A link](https://example.com)\n")]
    public void Other_first_lines_stay_as_they_are(string text) => Assert.Null(ListTyping.TitleLine(text));

    [Fact]
    public void A_long_first_line_is_a_paragraph() => Assert.Null(ListTyping.TitleLine(new string('a', 101) + "\n"));

    [Theory]
    [InlineData("# Title\n\nText", "\nText")]
    [InlineData("# Title", "")]
    [InlineData("## Part\nText", "## Part\nText")]
    [InlineData("Text", "Text")]
    public void A_note_can_be_shown_without_its_title(string text, string expected) => Assert.Equal(expected, MarkdownRenderer.WithoutTitle(text));

    [Theory]
    [InlineData("- [ ] Ask the office (@2026-12-28 11:51)", "- [ ] Ask the office")]
    [InlineData("Write to a@b.in (soon)", "Write to a@b.in (soon)")]
    public void A_line_can_be_shown_without_its_reminder(string line, string expected) => Assert.Equal(expected, NoteTasks.WithoutTimes(line));

    [Theory]
    [InlineData(10, "1 KB")]
    [InlineData(340 * 1024, "340 KB")]
    [InlineData(2202010, "2.1 MB")]
    public void Sizes_read_as_in_other_apps(long bytes, string expected) => Assert.Equal(expected, DocumentLoader.SizeText(bytes));
}
