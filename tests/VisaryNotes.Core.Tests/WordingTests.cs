using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using VisaryNotes.Core.Documents;
using VisaryNotes.Core.Localization;
using VisaryNotes.Core.Rendering;

namespace VisaryNotes.Core.Tests;

public partial class WordingTests
{
    [GeneratedRegex("(?<![\\w.])T\\(\\s*\"((?:[^\"\\\\]|\\\\.)*)\"")]
    private static partial Regex Text();

    [GeneratedRegex("(?<![\\w.])N\\([^\"]+?, \"((?:[^\"\\\\]|\\\\.)*)\", \"((?:[^\"\\\\]|\\\\.)*)\"\\)")]
    private static partial Regex Counted();

    // A choice between two texts inside T( ... ) is written as T(x ? "a" : "b").
    [GeneratedRegex("(?<![\\w.])T\\([^\"()]+\\? \"((?:[^\"\\\\]|\\\\.)*)\" : \"((?:[^\"\\\\]|\\\\.)*)\"\\)")]
    private static partial Regex Choice();

    [GeneratedRegex("\\{l:T '((?:[^'\\\\]|\\\\.)*)'\\}")]
    private static partial Regex Xaml();

    /// <summary>Every text in the source that is shown to people.</summary>
    internal static SortedSet<string> InSource([CallerFilePath] string here = "")
    {
        var src = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "src"));
        var found = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(src, "*.*", SearchOption.AllDirectories).Where(f => f.EndsWith(".cs") || f.EndsWith(".xaml")))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") || file.EndsWith("L.cs"))
                continue;
            var text = File.ReadAllText(file);
            foreach (var pattern in file.EndsWith(".xaml") ? new[] { Xaml() } : [Text(), Counted(), Choice()])
                foreach (Match m in pattern.Matches(text))
                    foreach (Group g in m.Groups.Cast<Group>().Skip(1))
                        found.Add(Regex.Unescape(g.Value));
        }
        return found;
    }

    [Fact]
    public void Every_text_has_a_hindi_translation_with_the_same_places_for_values()
    {
        var hindi = L.Load("hi");
        var source = InSource();
        Assert.True(source.Count > 25, "The search for texts found too few of them.");
        Assert.Empty(source.Where(s => !hindi.TryGetValue(s, out var t) || t.Length == 0));
        Assert.Empty(hindi.Keys.Where(k => !source.Contains(k)));
        static string Places(string s) => string.Join(' ', Regex.Matches(s, @"\{\d[^}]*\}").Select(m => m.Value).Order());
        Assert.Empty(hindi.Where(p => Places(p.Key) != Places(p.Value)).Select(p => p.Key));
    }

    [Fact]
    public void The_language_follows_the_phone_unless_one_is_chosen()
    {
        try
        {
            L.Use("", CultureInfo.GetCultureInfo("hi-IN"));
            Assert.Equal("hi", L.Language);
            Assert.Equal("5 दिन बचे हैं", L.N(5, "1 day left", "{0} days left"));
            L.Use("en", CultureInfo.GetCultureInfo("hi-IN"));
            Assert.Equal("5 days left", L.N(5, "1 day left", "{0} days left"));
            L.Use(null, CultureInfo.GetCultureInfo("fr-FR"));
            Assert.Equal("en", L.Language);
        }
        finally
        {
            L.Use("en", CultureInfo.InvariantCulture);
        }
    }
}

public class PageMessageTests
{
    [Fact]
    public void Messages_from_a_page_are_read()
    {
        var url = "visary://msg?n=7&d=" + Uri.EscapeDataString("""[{"f":0.25,"page":3,"k":"progress"},{"k":"tap"}]""");
        Assert.Equal(7, PageMessages.Number(url));
        var list = PageMessages.Parse(url)!;
        Assert.Equal(["progress", "tap"], list.Select(m => m.Kind));
        Assert.Equal((0.25, 3, 0), (list[0].Number("f"), list[0].Int("page"), list[0].Int("missing")));
    }

    [Theory]
    [InlineData("visary://msg?n=7&d=%7Bnot json")]
    [InlineData("visary://msg?n=7&d=%22text%22")]
    [InlineData("visary://msg?n=7&d=%5B1,null,%7B%22k%22:5%7D%5D")]
    public void A_malformed_message_is_ignored(string url) => Assert.Empty(PageMessages.Parse(url)!);

    [Fact]
    public void Other_addresses_are_not_messages() => Assert.Null(PageMessages.Parse("https://example.com/"));

    [Fact]
    public void Values_cannot_break_out_of_a_call()
    {
        Assert.Equal("window.vnGoPage && window.vnGoPage(3,0.5)", PageMessages.Call("vnGoPage", 3, 0.5));
        var call = PageMessages.Call("vnFind", "\");alert(1)</script>\u2028");
        // Only the two quotes the call itself writes: none of the text's own.
        Assert.Equal(2, call.Count(c => c == '"'));
        Assert.DoesNotContain("</script>", call);
        Assert.DoesNotContain("\u2028", call);
    }

    [Theory]
    [InlineData("file", DocumentKind.Pptx, "file.pptx")]
    [InlineData("DOC-1.doc", DocumentKind.Docx, "DOC-1.docx")]
    [InlineData("download.bin", DocumentKind.Xlsx, "download.xlsx")]
    [InlineData("Notes 1.2 final", DocumentKind.Pdf, "Notes 1.2 final.pdf")]
    [InlineData("read.markdown", DocumentKind.Markdown, "read.markdown")]
    public void A_name_gets_the_ending_the_file_needs(string name, DocumentKind kind, string expected) =>
        Assert.Equal(expected, DocumentLoader.WithExtension(name, kind));
}
