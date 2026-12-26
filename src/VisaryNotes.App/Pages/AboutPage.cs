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
        ("Figtree", "figtree-OFL"), ("Literata", "literata-OFL"), ("JetBrains Mono", "jetbrainsmono-OFL"), ("Tinos", "tinos-Apache-2.0"),
        ("PdfPig", "pdfpig-Apache-2.0"), ("Markdig", "markdig-BSD-2-Clause"), ("SQLite-net", "sqlite-net-MIT"), ("SQLitePCLRaw", "sqlitepclraw-Apache-2.0"), (".NET MAUI", "dotnet-MIT")
    ];

    private readonly WebView _web = NoteWebView.Create();
    private readonly ThemeService _themes;
    private readonly SettingsService _settings;

    public AboutPage(ThemeService themes, SettingsService settings)
    {
        _themes = themes;
        _settings = settings;
        SetDynamicResource(BackgroundColorProperty, "Paper");
        Shell.SetNavBarIsVisible(this, false);
        var pill = new ActionPill();
        var dock = new Grid { VerticalOptions = LayoutOptions.End, Padding = (Thickness)Application.Current!.Resources["InsetPillRow"], Children = { pill } };
        Content = new Grid { Children = { _web, dock } };
        new WebChrome(_web, () => null, () => dock).Track(dock, pill);
        pill.SetActions([new PillAction(Icons.Back, T("Back"), () => Go.BackAsync(this), IsPrimary: true)]);
    }

    public async void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        string markdown;
        if (query.TryGetValue("page", out var page) && page?.ToString() == "licences")
        {
            var parts = new List<string> { $"# {T("Licences")}" };
            foreach (var (name, file) in Licences)
                parts.Add($"## {name}\n\n```\n{(await ReadAsync($"licenses/{file}.txt")).Trim()}\n```");
            markdown = string.Join("\n\n", parts);
        }
        else
        {
            markdown = await ReadAsync($"privacy.{L.Language}.md");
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
