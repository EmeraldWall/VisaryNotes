using VisaryNotes.App.Controls;
using VisaryNotes.App.Services;
using VisaryNotes.Core.Data;
using VisaryNotes.Core.Theming;
using static VisaryNotes.Core.Localization.L;

namespace VisaryNotes.App.Pages;

public partial class SettingsPage : ContentPage
{
    private Window? _window;
    private readonly SettingsService _settings;
    private readonly ThemeService _themes;
    private readonly DocumentService _docs;
    private readonly LibraryRepository _repo;

    public SettingsPage(SettingsService settings, ThemeService themes, DocumentService docs, LibraryRepository repo)
    {
        _settings = settings;
        _themes = themes;
        _docs = docs;
        _repo = repo;
        InitializeComponent();

        var hands = new Segments();
        hands.SetItems([T("Left"), T("Centre"), T("Right")], (int)settings.Hand);
        hands.SelectedChanged += (_, i) => _settings.Hand = (Handedness)i;
        HandCard.Below = hands;
        var densities = new Segments();
        densities.SetItems([T("Comfortable"), T("Compact"), T("Dense")], (int)settings.Density);
        densities.SelectedChanged += (_, i) => _settings.Density = (Density)i;
        DensityCard.Below = densities;
        ThemeCard.Below = _themeGrid;
        BuildThemes();

        var size = new Label { Style = (Style)Application.Current!.Resources["Body"], VerticalOptions = LayoutOptions.Center, HorizontalTextAlignment = TextAlignment.Center, MinimumWidthRequest = ThemeCatalog.Token("space", "sp-8") };
        void Step(int by)
        {
            _settings.ReadingFontSize += by;
            size.Text = _settings.ReadingFontSize.ToString("0", Culture);
        }
        Step(0);
        TextSizeCard.Beside = new HorizontalStackLayout
        {
            Spacing = ThemeCatalog.Token("space", "sp-1"),
            Children = { Pressable.Step(Icons.Minus, T("Smaller text"), () => Step(-1)), size, Pressable.Step(Icons.Plus, T("Larger text"), () => Step(1)) }
        };

        // Languages are named in themselves, so whoever needs one can read it.
        string[] codes = ["", .. Core.Localization.L.Languages.Select(l => l.Code)];
        var languages = new Segments();
        languages.SetItems([T("Phone"), .. Core.Localization.L.Languages.Select(l => l.Name)], Math.Max(0, Array.IndexOf(codes, LanguageService.Chosen)));
        languages.SelectedChanged += (_, i) =>
        {
            LanguageService.Chosen = codes[i];
            App.OnLanguageMayHaveChanged();
        };

        LanguageCard.Below = languages;

        BackupRow.OnTap(BackUpAsync);
        RestoreRow.OnTap(RestoreAsync);
        ImportRow.OnTap(ImportAsync);
        CleanRow.OnTap(CleanUpAsync);
        ReminderRow.OnTap(() => { ReminderService.OpenExactTimesSettings(); return Task.CompletedTask; });
        PrivacyRow.OnTap(() => Go.ToAsync("about?page=privacy"));
        LicencesRow.OnTap(() => Go.ToAsync("about?page=licences"));
        Version.Text = T("VisaryNotes {0} by VISHVPlus", AppInfo.VersionString);
        // A test build also says what it runs on and how fast it opened.
        if (AppInfo.PackageName.Contains(".test", StringComparison.Ordinal))
            Version.Text += $"\n.NET {Environment.Version.Major}, {StartTime.Taken?.TotalSeconds.ToString("0.0", Culture)} s";
        // The system page for exact alarms is a separate screen, so the status is read again on return.
        Loaded += (_, _) =>
        {
            ShowReminderStatus();
            _ = ShowStorageAsync();
            _window = Window;
            if (_window is not null)
                _window.Resumed += OnResumed;
        };
        Unloaded += (_, _) =>
        {
            if (_window is not null)
                _window.Resumed -= OnResumed;
        };
    }

    private void OnResumed(object? sender, EventArgs e) => ShowReminderStatus();

    private void ShowReminderStatus() => ReminderRow.Note = ReminderService.ExactTimes
        ? T("On. Task reminders arrive on the minute.")
        : T("Off. Reminders can be up to 10 minutes late, or an hour when the phone has not been used for long. Tap to allow exact times.");

    private readonly Grid _themeGrid = new() { ColumnSpacing = ThemeCatalog.Token("space", "sp-2"), RowSpacing = ThemeCatalog.Token("space", "sp-2") };

    private static string NameOf(Theme theme) => theme.Name switch
    {
        "Daylight" => T("Daylight"),
        "Sepia" => T("Sepia"),
        "Dusk" => T("Dusk"),
        "Night" => T("Night"),
        "OLED" => T("Black"),
        "High Contrast Light" => T("High contrast, light"),
        "High Contrast Dark" => T("High contrast, dark"),
        _ => theme.Name
    };

    /// <summary>Every theme as a small page in its own colours, with a line marked in its own highlighter.</summary>
    private void BuildThemes()
    {
        const int Columns = 3;
        _themeGrid.Clear();
        _themeGrid.ColumnDefinitions = [new(GridLength.Star), new(GridLength.Star), new(GridLength.Star)];
        _themeGrid.RowDefinitions = [];
        var (line, gap) = (ThemeCatalog.Token("space", "sp-1"), ThemeCatalog.Token("space", "sp-2"));
        for (var i = 0; i < ThemeCatalog.Themes.Count; i++)
        {
            var theme = ThemeCatalog.Themes[i];
            var on = theme == _themes.Current;
            BoxView Bar(string color, double width) => new() { HeightRequest = line, WidthRequest = width, Color = Color.FromArgb(color), HorizontalOptions = LayoutOptions.Start };
            var page = new Border
            {
                StrokeThickness = on ? 2 : 1,
                StrokeShape = Pressable.Corner,
                BackgroundColor = Color.FromArgb(theme.Paper),
                // The thicker edge of the chosen one goes inwards, so all names stay on one line.
                Padding = on ? gap - 1 : gap,
                Content = new VerticalStackLayout
                {
                    Spacing = line,
                    Children = { Bar(theme.Ink, 40), Bar(theme.Soft, 56), new BoxView { HeightRequest = gap, WidthRequest = 48, Color = Color.FromArgb(theme.Highlight), HorizontalOptions = LayoutOptions.Start }, Bar(theme.Accent, 28) }
                }
            };
            page.SetDynamicResource(Border.StrokeProperty, on ? "AccentBrush" : "LineBrush");
            var tile = new Pressable(() =>
            {
                _themes.Apply(theme.Name);
                BuildThemes();
                return Task.CompletedTask;
            })
            {
                Content = new VerticalStackLayout
                {
                    Spacing = line,
                    Children =
                    {
                        page,
                        new Label { Text = NameOf(theme), Style = (Style)Application.Current!.Resources[on ? "TileName" : "TileNameOff"] }
                    }
                }
            };
            SemanticProperties.SetDescription(tile, on ? NameOf(theme) + ", " + T("selected") : NameOf(theme));
            if (i % Columns == 0)
                _themeGrid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            _themeGrid.Add(tile, i % Columns, i / Columns);
        }
    }

    private async Task ShowStorageAsync()
    {
        var bytes = await _docs.StorageAsync();
        CleanRow.Note = T("Documents take {0}. Removes those not opened in 30 days. Highlights and quotes are kept.", Core.Documents.DocumentLoader.SizeText(bytes));
    }

    /// <summary>Clears out documents nobody reads any more, without losing what the user marked in them.</summary>
    private async Task CleanUpAsync()
    {
        var removed = await _repo.CleanUpDocumentsAsync(DateTime.UtcNow.AddDays(-30));
        if (removed.Count == 0)
        {
            _ = Notice.ShowAsync(this, T("Nothing to clean up. Every document was opened in the last 30 days."));
            return;
        }
        _ = Notice.ShowAsync(this, N(removed.Count, "1 document removed", "{0} documents removed"), T("Undo"), async () =>
        {
            foreach (var id in removed)
                await _repo.SaveToLibraryAsync(id);
        });
    }

    private async Task BackUpAsync()
    {
        try
        {
            if (await _docs.BackUpAsync())
                _ = Notice.ShowAsync(this, T("Backup saved. It is not locked, so keep it somewhere only you can open."));
        }
        catch (Exception ex)
        {
            await BottomSheet.AlertAsync(this, T("The backup could not be saved"), DocumentService.Reason(ex));
        }
    }

    private async Task RestoreAsync()
    {
        try
        {
            if (await _docs.RestoreAsync() is not { } result)
                return;
            _themes.Apply();
            BuildThemes();
            string?[] added =
            [
                result.Notes > 0 ? N(result.Notes, "1 note added", "{0} notes added") : null,
                result.Documents > 0 ? N(result.Documents, "1 document added", "{0} documents added") : null,
                result.Skipped > 0 ? N(result.Skipped, "1 was already on this phone.", "{0} were already on this phone.") : null
            ];
            await BottomSheet.AlertAsync(this, T("Backup restored"), result.Notes + result.Documents == 0
                ? T("Everything in it is already on this phone.")
                : string.Join("\n", added.OfType<string>()));
            await ReminderService.AskForSavedRemindersAsync(_repo);
            await ShowStorageAsync();
        }
        catch (Exception ex)
        {
            await BottomSheet.AlertAsync(this, T("The backup could not be restored"), DocumentService.Reason(ex));
        }
    }

    private async Task ImportAsync()
    {
        try
        {
            if (await _docs.ImportMarkdownAsync() is { } count)
                _ = Notice.ShowAsync(this, DocumentService.ImportedText(count));
        }
        catch (Exception ex)
        {
            await BottomSheet.AlertAsync(this, T("Import failed"), DocumentService.Reason(ex));
        }
    }

    /// <summary>Back closes an open sheet before it leaves the page.</summary>
    protected override bool OnBackButtonPressed() => BottomSheet.Dismiss(this) || base.OnBackButtonPressed();
}
