using VisaryNotes.Core.Data;

namespace VisaryNotes.Core.Tests;

public class FoundWordsTests
{
    [Theory]
    [InlineData("Monday Maths Tuesday Physics Friday Library", "friday", "\u2026Tuesday Physics Friday Library")]
    [InlineData("Visitors must sign", "visitors", "Visitors must sign")]
    [InlineData("nothing here", "gate", "nothing here")]
    public void A_match_comes_early_in_the_line(string passage, string query, string expected) => Assert.Equal(expected, FoundWords.Near(passage, query));

    [Fact]
    public void Matches_are_marked_where_words_start()
    {
        var pieces = FoundWords.Pieces("Reform the form, Forms due", "form due");
        Assert.Equal(["form", "Form", "due"], pieces.Where(p => p.Found).Select(p => p.Text));
        Assert.Equal("Reform the form, Forms due", string.Concat(pieces.Select(p => p.Text)));
    }

    [Fact]
    public void A_note_shows_without_its_signs() =>
        Assert.Equal("Leave form Ask the office today C#", FoundWords.Plain("# Leave form\n- [ ] Ask the **office** (@2026-12-28 11:51)\n> today C#"));

    [Fact]
    public void Hindi_matches_are_marked_whole() =>
        Assert.Equal([("परीक्षा", true), (" की तैयारी", false)], FoundWords.Pieces("परीक्षा की तैयारी", "परीक्षा"));
}
