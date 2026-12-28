using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using VisaryNotes.Core.Theming;

namespace VisaryNotes.Core.Tests;

/// <summary>The same targets as tools/design/contrast.py, so the app cannot ship a theme that fails them.</summary>
public class ThemeTests
{
    public static TheoryData<string> ThemeNames()
    {
        var data = new TheoryData<string>();
        foreach (var t in ThemeCatalog.Themes)
            data.Add(t.Name);
        return data;
    }

    [Fact]
    public void Seven_themes_with_Daylight_as_default()
    {
        Assert.Equal(7, ThemeCatalog.Themes.Count);
        Assert.Equal("Daylight", ThemeCatalog.Get(null).Name);
    }

    [Theory]
    [MemberData(nameof(ThemeNames))]
    public void Text_meets_contrast_targets(string name)
    {
        var t = ThemeCatalog.Get(name);
        foreach (var surface in new[] { t.Paper, t.Base, t.Card })
        {
            Assert.True(Contrast.Ratio(t.Ink, surface) >= 7, "main text");
            Assert.True(Contrast.Ratio(t.Soft, surface) >= 4.5, "secondary text");
            Assert.True(Contrast.Ratio(t.AccentText, surface) >= 4.5, "link text");
            Assert.True(Contrast.Ratio(t.Accent, surface) >= 3, "accent as a control");
            Assert.True(Contrast.Ratio(t.Line, surface) >= 3, "outline of a control");
        }
        Assert.All(new[] { "word", "sheet", "slides", "pdf" }, kind => Assert.True(Contrast.Ratio(t[kind], t.Card) >= 4.5, kind));
        Assert.True(Contrast.Ratio(t.OnAccent, t.Accent) >= 4.5, "label on accent");
        Assert.True(Contrast.Ratio(t.Ink, t.Highlight) >= 7, "text on highlight");
        Assert.True(Contrast.Ratio(t.Ink, t.Selection) >= 7, "text on selection");
    }

    [Fact]
    public void Tokens_are_readable()
    {
        Assert.Equal(16, ThemeCatalog.Token("space", "sp-4"));
        Assert.Equal(56, ThemeCatalog.Token("size", "h-primary"));
    }

    /// <summary>A style that reads a token of its own name asks for itself without end, and the app stops at its first page.</summary>
    [Fact]
    public void No_two_styles_or_tokens_share_a_name() =>
        Assert.Empty(Names().GroupBy(n => n).Where(g => g.Count() > 1).Select(g => g.Key));

    private static IEnumerable<string> Names([CallerFilePath] string here = "")
    {
        var app = Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "src", "VisaryNotes.App");
        return Directory.EnumerateFiles(Path.Combine(app, "Resources", "Styles"), "*.xaml", SearchOption.AllDirectories)
            .Append(Path.Combine(app, "App.xaml"))
            .SelectMany(f => Regex.Matches(File.ReadAllText(f), "x:Key=\"([^\"]+)\"").Select(m => m.Groups[1].Value));
    }
}
