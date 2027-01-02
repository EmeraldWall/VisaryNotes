using VisaryNotes.App.Services;
using VisaryNotes.Core.Theming;

namespace VisaryNotes.App.Controls;

/// <summary>
/// A short message with an optional action, such as "Note deleted, Undo", in the form of WinUI 3's info bar. It never
/// blocks the page: it sits just above the bottom bar and leaves after a few seconds. Undo makes every removal safe to
/// try, which is what lets people act without a confirmation step.
/// </summary>
public static class Notice
{
    private static readonly Dictionary<Page, View> Shown = new();

    public static async Task ShowAsync(ContentPage page, string message, string? action = null, Func<Task>? run = null, View? above = null, Task? until = null)
    {
        if (page.Content is not Grid root)
            return;
        if (Shown.Remove(page, out var old))
            root.Remove(old);

        double Space(string key) => ThemeCatalog.Token("space", key);
        var row = new Grid
        {
            ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto)],
            ColumnSpacing = Space("sp-2"),
            Padding = new Thickness(Space("sp-4"), Space("sp-1"), action is null ? Space("sp-4") : Space("sp-1"), Space("sp-1")),
            MinimumHeightRequest = ThemeCatalog.Token("size", "h-control")
        };
        row.Add(new Label
        {
            Text = message,
            Style = (Style)Application.Current!.Resources["Small"],
            LineBreakMode = LineBreakMode.WordWrap,
            MaxLines = 5
        });

        var bar = new Raised
        {
            VerticalOptions = LayoutOptions.End,
            Content = row,
            ZIndex = 900,
            Opacity = 0
        };

        // The bar below may get its height after the message is shown, when the app opens with a file.
        void Place(object? sender = null, EventArgs? e = null) =>
            bar.Margin = new Thickness(Space("sp-3"), 0, Space("sp-3"), (above is { IsVisible: true, Height: > 0 } ? above.Height : 0) + Space("sp-3"));
        Place();
        if (above is not null)
        {
            above.SizeChanged += Place;
            bar.Unloaded += (_, _) => above.SizeChanged -= Place;
        }

        async Task Hide()
        {
            if (!Shown.TryGetValue(page, out var current) || current != bar)
                return;
            Shown.Remove(page);
            await bar.FadeToAsync(0, Motion.Fast);
            root.Remove(bar);
        }

        if (action is not null && run is not null)
        {
            var button = new Pressable(async () =>
            {
                await Hide();
                await run();
            })
            {
                MinimumWidthRequest = ThemeCatalog.Token("size", "h-control"),
                HeightRequest = ThemeCatalog.Token("size", "h-control"),
                Padding = new Thickness(Space("sp-3"), 0),
                Content = new Label { Text = action, Style = (Style)Application.Current.Resources["LinkText"] }
            };
            SemanticProperties.SetDescription(button, action);
            row.Add(button, 1);
        }

        Grid.SetRowSpan(bar, Math.Max(1, root.RowDefinitions.Count));
        Grid.SetColumnSpan(bar, Math.Max(1, root.ColumnDefinitions.Count));
        root.Add(bar);
        Shown[page] = bar;
        SemanticScreenReader.Default.Announce(message);
        await bar.FadeToAsync(1, Motion.Fast);
        // Until the work is done when the message is about work. Longer when there is something to press or a sentence to read.
        await (until is null ? Task.Delay(action is null && message.Length < 40 ? 3000 : 6000) : Task.WhenAny(until));
        await Hide();
    }
}
