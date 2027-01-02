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

        Preview.TextSize = settings.ReadingFontSize;
        ThemeCard.Below = _themeGrid;
        BuildThemes();
        var size = new TextSizeSlider(settings);
        size.Changed += s => Preview.TextSize = s;
        TextSizeCard.Below = size;

        // Languages are named in themselves, so whoever needs one can read it.
        string[] codes = ["", .. Core.Localization.L.Languages.Select(l => l.Code)];
        Choose(LanguageCard, [(T("Same as the phone"), null), .. Core.Localization.L.Languages.Select(l => (l.Name, (string?)null))],
            Math.Max(0, Array.IndexOf(codes, LanguageService.Chosen)), i =>
            {
                LanguageService.Chosen = codes[i];
                App.OnLanguageMayHaveChanged();
            });
        Choose(DensityCard, [(T("Comfortable"), null), (T("Compact"), null), (T("Dense"), T("Shows only the name."))], (int)settings.Density, i => _settings.Density = (Density)i);
        Choose(HandCard, [(T("Left"), T("For the left thumb")), (T("Centre"), null), (T("Right"), T("For the right thumb"))], (int)settings.Hand, i => _settings.Hand = (Handedness)i);

        var gap = ThemeCatalog.Token("space", "sp-2");
        var backup = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Star)], ColumnSpacing = gap };
        backup.Add(SettingCard.Button(T("Back up"), BackUpAsync), 0);
        backup.Add(SettingCard.Button(T("Restore"), RestoreAsync), 1);
        BackupCard.Below = backup;
        ImportCard.Act(T("Import"), ImportAsync);
        StorageCard.Expand(new VerticalStackLayout
        {
            Padding = ThemeCatalog.Token("space", "sp-4"),
            Spacing = ThemeCatalog.Token("space", "sp-3"),
            Children =
            {
                new Label { Text = T("Removes documents not opened in 30 days. Your highlights and quotes are kept."), Style = (Style)Application.Current!.Resources["Note"] },
                SettingCard.Button(T("Clean up"), CleanUpAsync)
            }
        });
        ReminderCard.Lead(() => { ReminderService.OpenExactTimesSettings(); return Task.CompletedTask; }, outside: true);

        AboutCard.Picture = AppPicture();
        AboutCard.Note = T("Version {0} by VISHVPlus", AppInfo.VersionString);
        // A test build also says what it runs on and how fast it opened.
        if (AppInfo.PackageName.Contains(".test", StringComparison.Ordinal))
            AboutCard.Note += $"\n.NET {Environment.Version.Major}, {StartTime.Taken?.TotalSeconds.ToString("0.0", Culture)} s";
        AboutCard.Expand(new VerticalStackLayout
        {
            Padding = (Thickness)Application.Current.Resources["InsetRowOut"],
            Children = { Link(T("Privacy"), "about?page=privacy"), Link(T("Licences"), "about?page=licences") }
        });
        foreach (var card in new[] { LanguageCard, DensityCard, HandCard, StorageCard, AboutCard })
            card.Opened += async (_, _) =>
            {
                // What opened below the edge of the screen comes into view.
                await Task.Delay(50);
                await Scroll.ScrollToAsync(card, ScrollToPosition.MakeVisible, true);
            };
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

    /// <summary>A card that opens to show its choices and says on the right which one is set.</summary>
    private static void Choose(SettingCard card, IReadOnlyList<(string Name, string? Note)> choices, int selected, Action<int> set)
    {
        var list = new RadioList(choices, selected);
        list.Chosen += i =>
        {
            card.Value = choices[i].Name;
            set(i);
        };
        card.Value = choices[selected].Name;
        card.Expand(list);
    }

    private static Pressable Link(string name, string page)
    {
        var line = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto)], Children = { new Label { Text = name, Style = (Style)Application.Current!.Resources["Body"], VerticalOptions = LayoutOptions.Center } } };
        line.Add(Icons.Make(Icons.Forward, "Soft"), 1);
        var row = new Pressable(() => Go.ToAsync(page))
        {
            MinimumHeightRequest = ThemeCatalog.Token("size", "h-control"),
            Padding = new Thickness(SettingCard.TextEdge, 0, ThemeCatalog.Token("space", "sp-3"), 0),
            Content = line
        };
        SemanticProperties.SetDescription(row, name);
        return row;
    }

    /// <summary>The app's own icon, drawn from the same picture the launcher uses.</summary>
    private static Border AppPicture()
    {
        var size = ThemeCatalog.Token("size", "icon");
        return new Border
        {
            WidthRequest = size, HeightRequest = size, StrokeThickness = 0, StrokeShape = Pressable.Corner, VerticalOptions = LayoutOptions.Center,
            BackgroundColor = Color.FromArgb("#FFD21F"),
            // The launcher shows the middle two thirds of an icon.
            Content = new Image { Source = "vn_icon_foreground", WidthRequest = size, HeightRequest = size, Scale = 1.6, HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Center }
        };
    }

    private void OnResumed(object? sender, EventArgs e) => ShowReminderStatus();

    private void ShowReminderStatus()
    {
        ReminderCard.Value = ReminderService.ExactTimes ? T("On") : T("Off");
        ReminderCard.Note = ReminderService.ExactTimes
            ? T("Task reminders arrive on the minute.")
            : T("Reminders can be up to 10 minutes late, or an hour when the phone has not been used for long.");
    }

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

    /// <summary>
    /// Every theme as a small page in its own colours, with a line marked in its own highlighter. The first one is half
    /// light and half dark, because it follows the phone.
    /// </summary>
    private void BuildThemes()
    {
        const int Columns = 4;
        _themeGrid.Clear();
        _themeGrid.ColumnDefinitions = [.. Enumerable.Range(0, Columns).Select(_ => new ColumnDefinition(GridLength.Star))];
        _themeGrid.RowDefinitions = [new(GridLength.Auto), new(GridLength.Auto)];
        var follows = _themes.FollowsPhone;
        ThemeCard.Value = follows ? T("Same as the phone") : NameOf(_themes.Current);
        Theme[] halves = [ThemeCatalog.Get("Daylight"), ThemeCatalog.Get("Dusk")];
        var both = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Star)] };
        both.Add(Page(halves[0], 0.5), 0);
        both.Add(Page(halves[1], 0.5), 1);
        Add(0, ThemeService.Phone, T("Same as the phone"), both, follows);
        for (var i = 0; i < ThemeCatalog.Themes.Count; i++)
        {
            var theme = ThemeCatalog.Themes[i];
            Add(i + 1, theme.Name, NameOf(theme), Page(theme, 1), !follows && theme == _themes.Current);
        }

        static Grid Page(Theme theme, double width)
        {
            var (line, gap) = (ThemeCatalog.Token("space", "sp-1"), ThemeCatalog.Token("space", "sp-2"));
            BoxView Bar(string color, double w, double h) => new() { HeightRequest = h, WidthRequest = w * width, Color = Color.FromArgb(color), HorizontalOptions = LayoutOptions.Start };
            return new Grid
            {
                BackgroundColor = Color.FromArgb(theme.Paper),
                Padding = gap,
                Children = { new VerticalStackLayout { Spacing = line, Children = { Bar(theme.Ink, 30, line), Bar(theme.Soft, 42, line), Bar(theme.Highlight, 36, gap), Bar(theme.Accent, 20, line) } } }
            };
        }

        void Add(int at, string choice, string name, View page, bool on)
        {
            var tile = new Pressable(() =>
            {
                _themes.Apply(choice);
                BuildThemes();
                return Task.CompletedTask;
            })
            {
                StrokeThickness = on ? 2 : 1,
                MinimumHeightRequest = ThemeCatalog.Token("size", "h-control"),
                Content = page
            };
            tile.SetDynamicResource(Border.StrokeProperty, on ? "AccentBrush" : "LineBrush");
            SemanticProperties.SetDescription(tile, on ? name + ", " + T("selected") : name);
            _themeGrid.Add(tile, at % Columns, at / Columns);
        }
    }

    private async Task ShowStorageAsync()
    {
        var bytes = await _docs.StorageAsync();
        StorageCard.Value = Core.Documents.DocumentLoader.SizeText(bytes);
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
