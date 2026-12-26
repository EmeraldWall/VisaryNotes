using Microsoft.Maui.Controls.Shapes;
using VisaryNotes.App.Services;
using VisaryNotes.Core.Localization;
using VisaryNotes.Core.Theming;
using static VisaryNotes.Core.Localization.L;

namespace VisaryNotes.App.Controls;

/// <summary>One action in a sheet: what it says and what it does.</summary>
public sealed record SheetOption(string Label, Func<Task> Run);

/// <summary>
/// The app's only popup: a bottom sheet in the Act zone instead of a centred system dialog.
/// Paper surface with a 2dp ink rule on top and 4dp top corners, 56dp rows and buttons,
/// the primary button filled with the accent on the side of the user's hand. A tap on the scrim or the back
/// button cancels. The sheet is laid over the page's root grid, so it needs no extra window or navigation.
/// </summary>
public static class BottomSheet
{
    private const int Cancelled = -1, Accepted = -2;
    /// <summary>Longer lists, such as the contents of a book, make their rows only as they scroll into view.</summary>
    private const int LongList = 30;

    private static readonly Dictionary<Page, Action> Open = new();

    /// <summary>A list of choices. Returns the place of the chosen one, or -1 when cancelled.</summary>
    /// <param name="levels">How deep each choice sits in an outline, from 1.</param>
    public static Task<int> PickAsync(ContentPage page, string title, IReadOnlyList<string> options, string? message = null, IReadOnlyList<int>? levels = null) =>
        ShowAsync(page, title, message, options, primary: null, secondary: T("Cancel"), levels: levels);

    /// <summary>A list of actions, the chosen one of which is run. Options that do not apply are passed as null.</summary>
    public static async Task MenuAsync(ContentPage page, string title, string? message, params SheetOption?[] options)
    {
        var shown = options.OfType<SheetOption>().ToList();
        var index = await PickAsync(page, title, shown.Select(o => o.Label).ToList(), message);
        if (index >= 0)
            await shown[index].Run();
    }

    /// <summary>A question with two answers. Returns true for the accept button.</summary>
    public static async Task<bool> ConfirmAsync(ContentPage page, string title, string message, string accept, View? body = null) =>
        await ShowAsync(page, title, message, [], accept, T("Cancel"), body) == Accepted;

    /// <summary>A message with one button.</summary>
    public static Task AlertAsync(ContentPage page, string title, string message) =>
        ShowAsync(page, title, message, [], primary: T("OK"), secondary: null);

    /// <summary>Something to look at, with an action. Returns true when the action was chosen.</summary>
    public static async Task<bool> DetailsAsync(ContentPage page, string title, View body, string action) =>
        await ShowAsync(page, title, null, [], action, T("Close"), new ScrollView { Content = body, MaximumHeightRequest = Math.Max(240, page.Height * 0.6) }) == Accepted;

    /// <summary>One line of text, such as a new name. Returns the trimmed text, or null when cancelled or empty.</summary>
    public static async Task<string?> PromptAsync(ContentPage page, string title, string initial, string accept, string placeholder = "",
        string? message = null, bool password = false, Keyboard? keyboard = null)
    {
        var entry = new Entry
        {
            Text = initial, Placeholder = placeholder, ReturnType = ReturnType.Done, ClearButtonVisibility = ClearButtonVisibility.WhileEditing,
            IsPassword = password, Keyboard = keyboard ?? (password ? Keyboard.Plain : Keyboard.Default)
        };
        SemanticProperties.SetDescription(entry, title);
        var field = new Border { Content = entry };
        if (Application.Current!.Resources.TryGetValue("Field", out var style) && style is Style s)
            field.Style = s;
        entry.Loaded += (_, _) =>
        {
            entry.Focus();
            entry.CursorPosition = 0;
            entry.SelectionLength = entry.Text?.Length ?? 0;
        };
        Action? submit = null;
        entry.Completed += (_, _) => submit?.Invoke();
        var result = await ShowAsync(page, title, message, [], accept, T("Cancel"), field, onOpen: s => submit = s);
        entry.PutAway();
        // A password may start or end with a space.
        var text = password ? entry.Text : entry.Text?.Trim();
        return result == Accepted && !string.IsNullOrEmpty(text) ? text : null;
    }

    /// <summary>The answer from <see cref="PickReminderAsync"/>: a time, or none to remove the reminder.</summary>
    public sealed record ReminderChoice(DateTime? At);

    /// <summary>
    /// When to be reminded: quick choices first, as most reminders are later today, tomorrow morning or next week,
    /// then any date and time. Returns null when cancelled.
    /// </summary>
    public static async Task<ReminderChoice?> PickReminderAsync(ContentPage page, string task, DateTime? current)
    {
        var now = DateTime.Now;
        var choices = new List<(string Label, DateTime At)>
        {
            (T("In 1 hour"), new DateTime(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0).AddHours(1))
        };
        if (now.Hour < 17)
            choices.Add((T("This evening"), now.Date.AddHours(18)));
        choices.Add((T("Tomorrow morning"), now.Date.AddDays(1).AddHours(9)));
        var toMonday = ((int)DayOfWeek.Monday - (int)now.DayOfWeek + 7) % 7;
        if (toMonday != 1)
            choices.Add((T("Next Monday"), now.Date.AddDays(toMonday == 0 ? 7 : toMonday).AddHours(9)));

        var labels = choices.Select(c => $"{c.Label}, {When(c.At)}").ToList();
        labels.Add(T("Pick a date and time"));
        if (current is not null)
            labels.Add(T("Remove reminder"));
        var picked = await PickAsync(page, string.IsNullOrWhiteSpace(task) ? T("Remind me") : T("Remind me: {0}", task), labels,
            current is { } c0 ? T("Now set for {0}", When(c0)) : null);
        if (picked < 0)
            return null;
        if (picked < choices.Count)
            return new ReminderChoice(choices[picked].At);
        if (picked > choices.Count)
            return new ReminderChoice(null);

        // Any date and time, chosen in the sheet itself rather than in Android's date and time dialogs.
        var chooser = new DateTimeChooser(current ?? choices[0].At);
        var body = new ScrollView { Content = chooser, MaximumHeightRequest = Math.Max(320, page.Height * 0.62) };
        return await ShowAsync(page, T("Pick a date and time"), null, [], T("Set"), T("Cancel"), body) == Accepted ? new ReminderChoice(chooser.Value) : null;
    }

    /// <summary>A reminder time as people say it: "Today 18:00", "Tomorrow 09:00", "Mon 3 Nov 09:00".</summary>
    public static string When(DateTime at)
    {
        var today = DateTime.Today;
        var day = at.Date == today ? T("Today") : at.Date == today.AddDays(1) ? T("Tomorrow") : at.ToString("ddd d MMM", L.Culture);
        return $"{day} {LanguageService.Time(at)}";
    }

    /// <summary>The same for a task in a note, which may have a day but no hour.</summary>
    public static string When(DateTime at, bool hasTime) => hasTime ? When(at) : When(at)[..^(LanguageService.Time(at).Length + 1)];

    /// <summary>A reminder time with its full date, for a note that leaves the phone and may be read another day.</summary>
    public static string Date(DateTime at, bool hasTime) => at.ToString("ddd d MMM yyyy", L.Culture) + (hasTime ? " " + LanguageService.Time(at) : "");

    /// <summary>Closes the open sheet on a page, as the back button does. Returns false if none was open.</summary>
    public static bool Dismiss(Page page)
    {
        if (!Open.TryGetValue(page, out var close))
            return false;
        close();
        return true;
    }

    /// <param name="body">Extra controls shown under the message, such as a text field or date pickers.</param>
    /// <param name="onOpen">Receives an action that submits the sheet, for a control in the body such as the keyboard's Done key.</param>
    private static async Task<int> ShowAsync(ContentPage page, string title, string? message, IReadOnlyList<string> options, string? primary, string? secondary,
        View? body = null, IReadOnlyList<int>? levels = null, Action<Action>? onOpen = null)
    {
        if (page.Content is not Grid root)
            return Cancelled;
        Dismiss(page);

        var done = new TaskCompletionSource<int>();
        var services = IPlatformApplication.Current!.Services;
        var theme = services.GetRequiredService<ThemeService>().Current;
        var hand = services.GetRequiredService<SettingsService>().Hand;
        var ink = ThemeService.Res("Ink");
        var paper = ThemeService.Res("Paper");
        var line = ThemeService.Res("Line");
        double Size(string group, string key) => ThemeCatalog.Token(group, key);
        double Font(string key) => (double)Application.Current!.Resources[key];
        Thickness Inset(string key) => (Thickness)Application.Current!.Resources[key];

        // The scrim dims the page so the sheet reads as the only thing to act on; black in every theme.
        var scrim = new BoxView { Color = Colors.Black, Opacity = 0 };
        var targetScrim = theme.IsDark ? 0.6 : 0.32;

        var content = new VerticalStackLayout { Padding = Inset("InsetSheet"), Spacing = Size("space", "sp-3") };
        var heading = new Label { Text = title, FontFamily = "FigtreeBold", FontSize = Font("FontTitle"), TextColor = ink, LineBreakMode = LineBreakMode.WordWrap, MaxLines = 4 };
        SemanticProperties.SetHeadingLevel(heading, SemanticHeadingLevel.Level1);
        content.Add(heading);
        if (!string.IsNullOrWhiteSpace(message))
            content.Add(new Label { Text = message, FontFamily = "FigtreeMedium", FontSize = Font("FontUi"), LineHeight = 1.4, TextColor = ink, LineBreakMode = LineBreakMode.WordWrap });
        if (body is not null)
            content.Add(body);

        Grid? overlay = null;
        Border? panel = null;
        async Task Close(int result)
        {
            if (done.Task.IsCompleted || overlay is null)
                return;
            Open.Remove(page);
            done.TrySetResult(result);
            await Task.WhenAll(scrim.FadeToAsync(0, 140), panel!.TranslateToAsync(0, 400, 160, Easing.CubicIn));
            root.Remove(overlay);
        }

        View Row(int index)
        {
            var label = new Label
            {
                Text = options[index],
                FontFamily = "FigtreeSemiBold",
                FontSize = Font("FontUi"),
                TextColor = ink,
                VerticalTextAlignment = TextAlignment.Center,
                VerticalOptions = LayoutOptions.Center,
                Margin = new Thickness(levels is null ? 0 : (levels[index] - 1) * Size("space", "sp-4"), 0, 0, 0)
            };
            var row = new Pressable(() => Close(index)) { MinimumHeightRequest = Size("size", "h-primary"), Padding = Inset("InsetRow"), Content = label };
            SemanticProperties.SetDescription(row, options[index]);
            return new VerticalStackLayout { Children = { row, new BoxView { HeightRequest = 1, Color = line } } };
        }

        if (options.Count > 0)
        {
            // Long lists scroll inside the sheet, which leaves a quarter of the page in view. The last row in sight is
            // cut in half, so it is plain that there is more.
            var row = Size("size", "h-primary") + 1;
            var most = Math.Max(240, root.Height * 0.75 - 190);
            if (options.Count * row > most)
                most = (Math.Floor(most / row - 0.5) + 0.5) * row;
            content.Add(new BoxView { HeightRequest = 1, Color = line });
            if (options.Count > LongList)
            {
                content.Add(new CollectionView
                {
                    HeightRequest = most,
                    ItemsSource = Enumerable.Range(0, options.Count).ToList(),
                    ItemTemplate = new DataTemplate(() =>
                    {
                        var host = new ContentView();
                        host.BindingContextChanged += (_, _) => host.Content = host.BindingContext is int i ? Row(i) : null;
                        return host;
                    })
                });
            }
            else
            {
                var list = new VerticalStackLayout();
                for (var i = 0; i < options.Count; i++)
                    list.Add(Row(i));
                content.Add(new ScrollView { Content = list, MaximumHeightRequest = most });
            }
        }

        var buttons = new Grid { ColumnSpacing = Size("space", "sp-2") };
        var labels = new List<(string Text, bool Primary)>();
        if (secondary is not null)
            labels.Add((secondary, false));
        if (primary is not null)
            labels.Add((primary, true));
        // The primary button sits on the side of the thumb; Centre keeps it on the right, as Android does.
        if (hand == Handedness.Left)
            labels.Reverse();
        for (var i = 0; i < labels.Count; i++)
        {
            var (text, isPrimary) = labels[i];
            buttons.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            var button = new Pressable(() => Close(isPrimary ? Accepted : Cancelled))
            {
                MinimumHeightRequest = Size("size", "h-primary"),
                StrokeThickness = isPrimary ? 0 : 2,
                Stroke = new SolidColorBrush(ink),
                StrokeShape = new RoundRectangle { CornerRadius = Size("radius", "r-1") },
                BackgroundColor = isPrimary ? ThemeService.Res("Accent") : paper,
                Content = new Label
                {
                    Text = text,
                    FontFamily = "FigtreeBold",
                    FontSize = Font("FontTitle"),
                    TextColor = isPrimary ? ThemeService.Res("OnAccent") : ink,
                    HorizontalTextAlignment = TextAlignment.Center,
                    VerticalTextAlignment = TextAlignment.Center
                }
            };
            SemanticProperties.SetDescription(button, text);
            buttons.Add(button, i, 0);
        }
        content.Add(buttons);

        panel = new Border
        {
            VerticalOptions = LayoutOptions.End,
            StrokeThickness = 0,
            BackgroundColor = paper,
            StrokeShape = new RoundRectangle { CornerRadius = new CornerRadius(Size("radius", "r-2"), Size("radius", "r-2"), 0, 0) },
            Content = new VerticalStackLayout { Children = { new BoxView { HeightRequest = 2, Color = ink }, content } },
            TranslationY = 400
        };

        overlay = new Grid { ZIndex = 1000 };
        overlay.Add(scrim);
        overlay.Add(panel);
        scrim.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(() => _ = Close(Cancelled)) });
        Grid.SetRowSpan(overlay, Math.Max(1, root.RowDefinitions.Count));
        Grid.SetColumnSpan(overlay, Math.Max(1, root.ColumnDefinitions.Count));
        root.Add(overlay);
        Open[page] = () => _ = Close(Cancelled);
        onOpen?.Invoke(() => _ = Close(Accepted));

        await Task.WhenAll(scrim.FadeToAsync(targetScrim, 160), panel.TranslateToAsync(0, 0, 200, Easing.CubicOut));
        return await done.Task;
    }
}
