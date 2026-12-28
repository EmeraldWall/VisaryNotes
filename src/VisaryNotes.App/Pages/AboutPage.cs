using VisaryNotes.App.Controls;
using VisaryNotes.App.Services;
using VisaryNotes.Core.Localization;
using VisaryNotes.Core.Rendering;
using static VisaryNotes.Core.Localization.L;

namespace VisaryNotes.App.Pages;

/// <summary>A page of text that comes with the app: about?page=privacy or about?page=licences.</summary>
public sealed class AboutPage : ContentPage, IQueryAttributable
{
    private static readonly (string Name, string File)[] Licences =
    [
        ("Figtree", "figtree-OFL"), ("Literata", "literata-OFL"), ("JetBrains Mono", "jetbrainsmono-OFL"), ("Tinos", "tinos-Apache-2.0"), ("Fluent System Icons", "fluent-icons-MIT"), ("WinUI", "winui-MIT"),
        ("PdfPig", "pdfpig-Apache-2.0"), ("Markdig", "markdig-BSD-2-Clause"), ("SQLite-net", "sqlite-net-MIT"), ("SQLitePCLRaw", "sqlitepclraw-Apache-2.0"), (".NET MAUI", "dotnet-MIT")
    ];

    private readonly PageBar _bar = new();
    private readonly WebView _web = NoteWebView.Create();
    private readonly ThemeService _themes;
    private readonly SettingsService _settings;

    public AboutPage(ThemeService themes, SettingsService settings)
    {
        _themes = themes;
        _settings = settings;
        Shell.SetNavBarIsVisible(this, false);
        Grid.SetRow(_web, 1);
        Content = new Grid { RowDefinitions = [new(GridLength.Auto), new(GridLength.Star)], Children = { _bar, _web } };
    }

    public async void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        string markdown;
        if (query.TryGetValue("page", out var page) && page?.ToString() == "licences")
        {
            _bar.Title = T("Licences");
            var parts = new List<string>();
            foreach (var (name, file) in Licences)
                parts.Add($"## {name}\n\n```\n{(await ReadAsync($"licenses/{file}.txt")).Trim()}\n```");
            markdown = string.Join("\n\n", parts);
        }
        else
        {
            _bar.Title = T("Privacy");
            markdown = await ReadAsync($"privacy.{L.Language}.md");
            // Its own title is the page's title, which the bar shows already.
            markdown = markdown[(markdown.IndexOf('\n') + 1)..];
        }
        // Licence texts are written in fixed lines, but they are for reading, so they wrap.
        var body = MarkdownRenderer.ToHtml(markdown).Replace("<pre>", "<pre style=\"white-space:pre-wrap\">");
        var html = HtmlRenderer.Page(body, ViewMode.Reading, new ReaderSettings(_themes.Current, _settings.ReadingFontSize));
        _web.Source = new HtmlWebViewSource { Html = html, BaseUrl = "file:///android_asset/" };
    }

    private static async Task<string> ReadAsync(string name)
    {
        using var reader = new StreamReader(await FileSystem.OpenAppPackageFileAsync(name));
        return await reader.ReadToEndAsync();
    }
}
