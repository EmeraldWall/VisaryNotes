using Microsoft.Maui.Controls.Shapes;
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
    private bool _ready;

    public SettingsPage(SettingsService settings, ThemeService themes, DocumentService docs, LibraryRepository repo)
    {
        _settings = settings;
        _themes = themes;
        _docs = docs;
        _repo = repo;
        InitializeComponent();

        Hands.SetItems([T("Left"), T("Centre"), T("Right")], (int)settings.Hand);
        Hands.SelectedChanged += (_, i) =>
        {
            _settings.Hand = (Handedness)i;
            BuildPill();
        };
        Densities.SetItems([T("Comfortable"), T("Compact"), T("Dense")], (int)settings.Density);
        Densities.SelectedChanged += (_, i) => _settings.Density = (Density)i;

        FontSizeLabel.Text = T("Text size {0}", settings.ReadingFontSize);
        void Step(int by)
        {
            _settings.ReadingFontSize += by;
            FontSizeLabel.Text = T("Text size {0}", _settings.ReadingFontSize);
        }
        Smaller.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(() => Step(-1)) });
        Larger.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(() => Step(1)) });

        Solid.IsToggled = settings.ReduceTransparency;
        Solid.Toggled += (_, e) =>
        {
            if (!_ready)
                return;
            _settings.ReduceTransparency = e.Value;
            _themes.Apply();
        };
        // Languages are named in themselves, so whoever needs one can read it.
        string[] codes = ["", .. Core.Localization.L.Languages.Select(l => l.Code)];
        Languages.SetItems([T("Phone"), .. Core.Localization.L.Languages.Select(l => l.Name)], Math.Max(0, Array.IndexOf(codes, LanguageService.Chosen)));
        Languages.SelectedChanged += (_, i) =>
        {
            LanguageService.Chosen = codes[i];
            App.OnLanguageMayHaveChanged();
        };

        void OnTap(Pressable row, Func<Task> run) => row.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(async () => await run()) });
        OnTap(BackupRow, BackUpAsync);
        OnTap(RestoreRow, RestoreAsync);
        OnTap(ImportRow, ImportAsync);
        OnTap(CleanRow, CleanUpAsync);
        OnTap(ReminderRow, () => { ReminderService.OpenExactTimesSettings(); return Task.CompletedTask; });
        OnTap(PrivacyRow, () => Go.ToAsync("about?page=privacy"));
        OnTap(LicencesRow, () => Go.ToAsync("about?page=licences"));
        var taken = StartTime.Taken is { } t ? " " + T("It opened in {0} seconds.", t.TotalSeconds.ToString("0.0", Culture)) : "";
        Version.Text = T("VisaryNotes {0} by VISHVPlus.", AppInfo.VersionString) + $" .NET {Environment.Version.Major}." + taken;
        Pill.HandChanged += (_, hand) => Hands.Selected = (int)hand;
        BuildThemes();
        BuildPill();
        _ready = true;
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

    private void ShowReminderStatus() => ReminderStatus.Text = ReminderService.ExactTimes
        ? T("On. Task reminders arrive on the minute.")
        : T("Off. Reminders can be up to 10 minutes late, or an hour when the phone has not been used for long. Tap to allow exact times.");

    private void BuildPill() =>
        Pill.SetActions([new PillAction(Icons.Back, T("Back to Library"), () => Go.BackAsync(this), IsPrimary: true)]);

    private void BuildThemes()
    {
        ThemeList.Clear();
        foreach (var theme in ThemeCatalog.Themes)
        {
            var on = theme.Name == _themes.Current.Name;
            var swatch = new Border
            {
                WidthRequest = ThemeCatalog.Token("size", "badge"),
                HeightRequest = ThemeCatalog.Token("size", "badge"),
                StrokeThickness = 1,
                StrokeShape = new RoundRectangle { CornerRadius = ThemeCatalog.Token("radius", "r-1") },
                BackgroundColor = Color.FromArgb(theme.Paper),
                Content = new VerticalStackLayout
                {
                    Spacing = ThemeCatalog.Token("space", "sp-1"),
                    VerticalOptions = LayoutOptions.Center,
                    Padding = new Thickness(ThemeCatalog.Token("space", "sp-1")),
                    Children =
                    {
                        new BoxView { HeightRequest = 4, Color = Color.FromArgb(theme.Ink) },
                        new BoxView { HeightRequest = 4, Color = Color.FromArgb(theme.Ink), WidthRequest = 20, HorizontalOptions = LayoutOptions.Start },
                        new BoxView { HeightRequest = 4, Color = Color.FromArgb(theme.Accent), WidthRequest = 14, HorizontalOptions = LayoutOptions.Start }
                    }
                }
            };
            swatch.SetDynamicResource(Border.StrokeProperty, "LineBrush");

            var note = theme.IsHighContrast ? T("Maximum contrast, glass off") : theme.IsDark ? T("Dark") : T("Light");
            var text = new VerticalStackLayout
            {
                VerticalOptions = LayoutOptions.Center,
                Children =
                {
                    new Label { Text = theme.Name, Style = (Style)Application.Current!.Resources["T1"] },
                    new Label { Text = theme.Name == ThemeCatalog.DefaultTheme ? T("Default") + ", " + note : note, Style = (Style)Application.Current.Resources["T2"] }
                }
            };
            var row = new Grid
            {
                ColumnDefinitions = { new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star) },
                ColumnSpacing = ThemeCatalog.Token("space", "sp-3"),
                Padding = (Thickness)Application.Current.Resources["InsetRow"],
                MinimumHeightRequest = ThemeCatalog.Token("size", "h-row")
            };
            row.Add(swatch, 0);
            row.Add(text, 1);

            var name = theme.Name;
            var item = new Pressable(() =>
            {
                _themes.Apply(name);
                BuildThemes();
                return Task.CompletedTask;
            })
            { Content = row };
            if (on)
            {
                // Selected state is shown by a bar and a fill, not by colour alone.
                var bar = new BoxView { WidthRequest = 4, HorizontalOptions = LayoutOptions.Start };
                bar.SetDynamicResource(BoxView.ColorProperty, "Accent");
                row.Add(bar, 0);
                item.SetDynamicResource(BackgroundColorProperty, "Fill");
            }
            SemanticProperties.SetDescription(item, on ? name + ", " + T("selected") : name);
            ThemeList.Add(item);
            ThemeList.Add(new BoxView { HeightRequest = 1, Color = ThemeService.Res("Line") });
        }
    }

    private async Task ShowStorageAsync()
    {
        var bytes = await _docs.StorageAsync();
        var size = bytes < 1024 * 1024 ? $"{Math.Ceiling(bytes / 1024.0):0} KB" : $"{bytes / (1024.0 * 1024):0.#} MB";
        StorageStatus.Text = T("Documents take {0}. Removes those not opened in 30 days. Highlights and quotes are kept.", size);
    }

    /// <summary>Clears out documents nobody reads any more, without losing what the user marked in them.</summary>
    private async Task CleanUpAsync()
    {
        var removed = await _repo.CleanUpDocumentsAsync(DateTime.UtcNow.AddDays(-30));
        if (removed.Count == 0)
        {
            _ = Notice.ShowAsync(this, T("Nothing to clean up. Every document was opened in the last 30 days."), above: PillRow);
            return;
        }
        _ = Notice.ShowAsync(this, N(removed.Count, "1 document removed", "{0} documents removed"), T("Undo"), async () =>
        {
            foreach (var id in removed)
                await _repo.SaveToLibraryAsync(id);
        }, PillRow);
    }

    private async Task BackUpAsync()
    {
        try
        {
            if (await _docs.BackUpAsync())
                _ = Notice.ShowAsync(this, T("Backup saved. It is not locked, so keep it somewhere only you can open."), above: PillRow);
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
                _ = Notice.ShowAsync(this, DocumentService.ImportedText(count), above: PillRow);
        }
        catch (Exception ex)
        {
            await BottomSheet.AlertAsync(this, T("Import failed"), DocumentService.Reason(ex));
        }
    }

    /// <summary>Back closes an open sheet before it leaves the page.</summary>
    protected override bool OnBackButtonPressed() => BottomSheet.Dismiss(this) || base.OnBackButtonPressed();
}
