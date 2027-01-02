using VisaryNotes.Core.Documents;
using Microsoft.Maui.Controls.Shapes;
using VisaryNotes.App.Services;
using VisaryNotes.Core.Localization;
using VisaryNotes.Core.Theming;
using static VisaryNotes.Core.Localization.L;

namespace VisaryNotes.App.Controls;

/// <summary>One action in a sheet: what it says and what it does.</summary>
public sealed record SheetOption(string Icon, string Label, Func<Task> Run);

/// <summary>
/// The app's only popup: a WinUI 3 dialog or menu that rises from the bottom edge, where the thumb is, instead of a
/// centred system dialog. A tap outside it or the back button cancels. The sheet is laid over the page's root grid, so
/// it needs no extra window or navigation.
/// </summary>
public static class BottomSheet
{
    private const int Cancelled = -1, Accepted = -2, Secondary = -3;
    /// <summary>Longer lists, such as the contents of a book, make their rows only as they scroll into view.</summary>
    private const int LongList = 30;

    private static readonly Dictionary<Page, Action> Open = new();

    /// <param name="Detail">A second part at the end of the row, such as a time.</param>
    /// <param name="Level">How deep the choice sits in an outline, from 1.</param>
    private sealed record Choice(string Label, string? Icon = null, string? Detail = null, int Level = 1);

    /// <summary>An outline to choose a place from. Returns the place of the chosen one, or -1 when cancelled.</summary>
    public static Task<int> PickAsync(ContentPage page, string title, IEnumerable<(string Label, int Level)> outline) =>
        ShowAsync(page, title, null, outline.Select(o => new Choice(o.Label, Level: o.Level)).ToList(), primary: null, secondary: T("Cancel"));

    /// <summary>A list of actions, the chosen one of which is run. Options that do not apply are passed as null.</summary>
    public static async Task MenuAsync(ContentPage page, string title, string? message, params SheetOption?[] options)
    {
        var shown = options.OfType<SheetOption>().ToList();
        var index = await ShowAsync(page, title, message, shown.Select(o => new Choice(o.Label, o.Icon)).ToList(), primary: null, secondary: T("Cancel"));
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

    /// <summary>Something to adjust while the page behind, which is not dimmed, shows the result. Returns true when it is to be reset.</summary>
    public static async Task<bool> AdjustAsync(ContentPage page, string title, string message, View body, string reset) =>
        await ShowAsync(page, title, message, [], T("Done"), reset, body, clear: true) == Secondary;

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
        var field = new Field { Content = entry };
        entry.Loaded += (_, _) =>
        {
            entry.Focus();
            entry.CursorPosition = 0;
            entry.SelectionLength = entry.Text?.Length ?? 0;
        };
        Action? submit = null;
        entry.Completed += (_, _) => submit?.Invoke();
        var result = await ShowAsync(page, title, message, [], accept, T("Cancel"), field, onOpen: accept => submit = accept);
        entry.PutAway();
        // A password may start or end with a space.
        var text = password ? entry.Text : entry.Text?.Trim();
        return result == Accepted && !string.IsNullOrEmpty(text) ? text : null;
    }

    /// <summary>
    /// A longer text to change, with other things that can be done with it listed below the field. Returns the text as
    /// it stands and the option chosen, -1 for the main button. Null when cancelled.
    /// </summary>
    public static async Task<(string Text, int Option)?> WriteAsync(ContentPage page, string title, string initial, string accept, string placeholder = "",
        string? message = null, params (string Icon, string Label)[] options)
    {
        var editor = LongText(page, title, initial, placeholder);
        var result = await ShowAsync(page, title, message, options.Select(o => new Choice(o.Label, o.Icon)).ToList(), accept, T("Cancel"), new Field { Content = editor });
        editor.PutAway();
        return result == Cancelled ? null : (editor.Text ?? "", result == Accepted ? -1 : result);
    }

    /// <summary>The same with buttons for bold, italic and underline. Returns how each letter looks too.</summary>
    public static async Task<(string Text, LetterLook[] Looks, int Option)?> WriteAsync(ContentPage page, string title, string initial, LetterLook[] looks, string accept, string placeholder,
        params (string Icon, string Label)[] options)
    {
        var editor = LongText(page, title, initial, placeholder);
        var buttons = new LookButtons(editor, looks);
        var body = new VerticalStackLayout { Spacing = ThemeCatalog.Token("space", "sp-2"), Children = { new Field { Content = editor }, buttons } };
        var result = await ShowAsync(page, title, null, options.Select(o => new Choice(o.Label, o.Icon)).ToList(), accept, T("Cancel"), body);
        editor.PutAway();
        return result == Cancelled ? null : (editor.Text ?? "", buttons.Looks, result == Accepted ? -1 : result);
    }

    private static Editor LongText(ContentPage page, string title, string initial, string placeholder)
    {
        var editor = new Editor { Text = initial, Placeholder = placeholder, AutoSize = EditorAutoSizeOption.TextChanges, MaximumHeightRequest = Math.Max(120, page.Height * 0.25) };
        SemanticProperties.SetDescription(editor, title);
        editor.Loaded += (_, _) =>
        {
            editor.Focus();
            editor.CursorPosition = editor.Text?.Length ?? 0;
        };
        return editor;
    }

    /// <summary>A place to sign with the finger. Returns the signature as a mark for a page, or null.</summary>
    public static async Task<string?> SignAsync(ContentPage page)
    {
        var pad = new SignaturePad();
        return await ShowAsync(page, T("Your signature"), T("Sign with your finger. It is kept on this phone to use again."), [], T("Use"), T("Cancel"), pad) == Accepted ? pad.Mark : null;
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

        // The label says the day, so the end of the row only adds the time.
        var rows = choices.Select(c => new Choice(c.Label, Icons.Alarm, LanguageService.Time(c.At))).ToList();
        rows.Add(new Choice(T("Pick a date and time"), Icons.Calendar));
        if (current is not null)
            rows.Add(new Choice(T("Remove reminder"), Icons.RemoveReminder));
        var picked = await ShowAsync(page, string.IsNullOrWhiteSpace(task) ? T("Remind me") : T("Remind me: {0}", task),
            current is { } c0 ? T("Now set for {0}", When(c0)) : null, rows, primary: null, secondary: T("Cancel"));
        if (picked < 0)
            return null;
        if (picked < choices.Count)
            return new ReminderChoice(choices[picked].At);
        if (picked > choices.Count)
            return new ReminderChoice(null);

        // Any date and time, chosen in the sheet itself rather than in Android's date and time dialogs.
        var chooser = new DateTimeChooser(current ?? choices[0].At);
        var body = new ScrollView { Content = chooser, MaximumHeightRequest = Math.Max(320, Math.Min(page.Height * 0.7, page.Height - 210)) };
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
    /// <param name="clear">The page stays as bright as it is, because it shows what the sheet changes.</param>
    /// <param name="onOpen">Receives an action that submits the sheet, for a control in the body such as the keyboard's Done key.</param>
    private static async Task<int> ShowAsync(ContentPage page, string title, string? message, IReadOnlyList<Choice> choices, string? primary, string? secondary,
        View? body = null, Action<Action>? onOpen = null, bool clear = false)
    {
        if (page.Content is not Grid root)
            return Cancelled;
        Dismiss(page);

        var done = new TaskCompletionSource<int>();
        var services = IPlatformApplication.Current!.Services;
        var theme = services.GetRequiredService<ThemeService>().Current;
        var hand = services.GetRequiredService<SettingsService>().Hand;
        double Space(string key) => ThemeCatalog.Token("space", key);
        var rowHeight = ThemeCatalog.Token("size", "h-control");
        Style Look(string key) => (Style)Application.Current!.Resources[key];

        // The scrim dims the page so the sheet reads as the only thing to act on; black in every theme.
        var scrim = new BoxView { Color = Colors.Black, Opacity = 0 };
        var targetScrim = clear ? 0.01 : theme.IsDark ? 0.6 : 0.32;

        // Text and buttons stand at the same distance from the edge. Rows reach further out, because what shows when one
        // is pressed is wider than its words.
        var (edge, reach) = (Space("sp-6"), Space("sp-3"));
        var content = new VerticalStackLayout { Padding = new Thickness(0, edge, 0, Space("sp-4")), Spacing = Space("sp-3") };
        void Put(View view, double side)
        {
            view.Margin = new Thickness(side, 0);
            content.Add(view);
        }

        var heading = new Label { Text = title, Style = Look("PageTitle"), LineBreakMode = LineBreakMode.WordWrap, MaxLines = 4 };
        SemanticProperties.SetHeadingLevel(heading, SemanticHeadingLevel.Level1);
        Put(heading, edge);
        if (!string.IsNullOrWhiteSpace(message))
        {
            var text = new Label { Text = message, Style = Look("Note"), LineHeight = 1.2 };
            text.SetDynamicResource(Label.TextColorProperty, "Ink");
            Put(text, edge);
        }
        if (body is not null)
            Put(body, edge);

        Grid? overlay = null;
        Border? panel = null;
        async Task Close(int result)
        {
            if (done.Task.IsCompleted || overlay is null)
                return;
            Open.Remove(page);
            done.TrySetResult(result);
            await Task.WhenAll(scrim.FadeToAsync(0, Motion.Fast), panel!.TranslateToAsync(0, panel!.Height, Motion.Fast, Easing.CubicIn));
            root.Remove(overlay);
        }

        View Row(int index)
        {
            var choice = choices[index];
            var line = new Grid
            {
                ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto)],
                ColumnSpacing = choice.Icon is null ? 0 : Space("sp-4"),
                Padding = new Thickness((choice.Level - 1) * Space("sp-4"), 0, 0, 0)
            };
            if (choice.Icon is { } icon)
                line.Add(Icons.Make(icon), 0);
            line.Add(new Label { Text = choice.Label, Style = Look("Body"), VerticalOptions = LayoutOptions.Center }, 1);
            if (choice.Detail is { } detail)
                line.Add(new Label { Text = detail, Style = Look("Second"), VerticalOptions = LayoutOptions.Center }, 2);
            var row = new Pressable(() => Close(index)) { MinimumHeightRequest = rowHeight, Padding = new Thickness(edge - reach, 0), Content = line };
            SemanticProperties.SetDescription(row, choice.Detail is null ? choice.Label : $"{choice.Label}, {choice.Detail}");
            return row;
        }

        if (choices.Count > 0)
        {
            // Long lists scroll inside the sheet, which leaves a quarter of the page in view. The last row in sight is
            // cut in half, so it is plain that there is more.
            var most = Math.Max(240, root.Height * 0.75 - 190);
            if (choices.Count * rowHeight > most)
                most = (Math.Floor(most / rowHeight - 0.5) + 0.5) * rowHeight;
            if (choices.Count > LongList)
            {
                Put(new CollectionView
                {
                    HeightRequest = most,
                    ItemsSource = Enumerable.Range(0, choices.Count).ToList(),
                    ItemTemplate = new DataTemplate(() =>
                    {
                        var host = new ContentView();
                        host.BindingContextChanged += (_, _) => host.Content = host.BindingContext is int i ? Row(i) : null;
                        return host;
                    })
                }, reach);
            }
            else
            {
                var list = new VerticalStackLayout();
                for (var i = 0; i < choices.Count; i++)
                    list.Add(Row(i));
                Put(new ScrollView { Content = list, MaximumHeightRequest = most }, reach);
            }
        }

        var buttons = new Grid { ColumnSpacing = Space("sp-2") };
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
            var button = new Pressable(() => Close(isPrimary ? Accepted : clear ? Secondary : Cancelled))
            {
                Style = Look(isPrimary ? "AccentButton" : "StandardButton"),
                Content = new Label { Text = text, Style = Look(isPrimary ? "AccentButtonText" : "ButtonText") }
            };
            SemanticProperties.SetDescription(button, text);
            buttons.Add(button, i, 0);
        }
        Put(buttons, edge);

        var corner = ThemeCatalog.Token("radius", "r-2");
        panel = new Border
        {
            VerticalOptions = LayoutOptions.End,
            StrokeThickness = clear || theme.IsHighContrast ? 1 : 0,
            StrokeShape = new RoundRectangle { CornerRadius = new CornerRadius(corner, corner, 0, 0) },
            Content = content,
            TranslationY = 400
        };
        panel.SetDynamicResource(Border.StrokeProperty, "LineBrush");
        panel.SetDynamicResource(VisualElement.BackgroundColorProperty, "Card");

        overlay = new Grid { ZIndex = 1000 };
        overlay.Add(scrim);
        overlay.Add(panel);
        scrim.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(() => _ = Close(Cancelled)) });
        Grid.SetRowSpan(overlay, Math.Max(1, root.RowDefinitions.Count));
        Grid.SetColumnSpan(overlay, Math.Max(1, root.ColumnDefinitions.Count));
        root.Add(overlay);
        Open[page] = () => _ = Close(Cancelled);
        onOpen?.Invoke(() => _ = Close(Accepted));

        await Task.WhenAll(scrim.FadeToAsync(targetScrim, Motion.Normal), panel.TranslateToAsync(0, 0, Motion.Normal, Motion.Curve));
        return await done.Task;
    }
}
