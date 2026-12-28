using VisaryNotes.App.Services;
using VisaryNotes.Core.Theming;
using static VisaryNotes.Core.Localization.L;

namespace VisaryNotes.App.Controls;

/// <summary>
/// One choice out of a few. As a segmented control the chosen part lies on top as a small card; as tabs only the short
/// accent line marks it. Either way the choice shows in weight and shape, not in colour alone.
/// </summary>
public sealed class Segments : ContentView
{
    private readonly List<(Border Box, Label Text, BoxView Mark)> _items = [];

    public event EventHandler<int>? SelectedChanged;

    public Segments() => ThemeService.Follow(this, Paint);

    /// <summary>Plain tabs that scroll sideways when they do not fit, for the top of a page.</summary>
    public bool Tabs { get; set; }

    public int Selected
    {
        get;
        set
        {
            field = value;
            Paint();
        }
    }

    public void SetItems(IReadOnlyList<string> labels, int selected)
    {
        _items.Clear();
        var row = new Grid();
        for (var i = 0; i < labels.Count; i++)
        {
            row.ColumnDefinitions.Add(new ColumnDefinition(Tabs ? GridLength.Auto : GridLength.Star));
            row.Add(Make(labels[i], i), i);
        }
        if (Tabs)
        {
            Content = new ScrollView { Orientation = ScrollOrientation.Horizontal, HorizontalScrollBarVisibility = ScrollBarVisibility.Never, Content = row };
        }
        else
        {
            var track = new Border { StrokeThickness = 0, StrokeShape = Pressable.Corner, Content = row };
            track.SetDynamicResource(BackgroundColorProperty, "Track");
            Content = track;
        }
        Selected = selected;
    }

    private Grid Make(string label, int index)
    {
        var text = new Label
        {
            Text = label,
            Style = (Style)Application.Current!.Resources["Small"],
            HorizontalTextAlignment = TextAlignment.Center,
            VerticalTextAlignment = TextAlignment.Center
        };
        var mark = new BoxView
        {
            WidthRequest = ThemeCatalog.Token("space", "sp-4"),
            HeightRequest = ThemeCatalog.Token("border", "pill-mark"),
            CornerRadius = 1.5,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.End,
            InputTransparent = true
        };
        mark.SetDynamicResource(BoxView.ColorProperty, "Accent");
        var box = new Border
        {
            StrokeThickness = 1,
            StrokeShape = Pressable.Corner,
            Padding = Tabs ? (Thickness)Application.Current.Resources["InsetButtonSmall"] : 0,
            Margin = Tabs ? 0 : ThemeCatalog.Token("space", "sp-1"),
            Content = new Grid { Children = { text, mark } }
        };
        // The whole height of the bar can be tapped, not only the card on it.
        var cell = new Grid { MinimumHeightRequest = ThemeCatalog.Token("size", "h-control"), Children = { box } };
        cell.GestureRecognizers.Add(new TapGestureRecognizer
        {
            Command = new Command(() =>
            {
                if (Selected == index)
                    return;
                Selected = index;
                SelectedChanged?.Invoke(this, index);
            })
        });
        _items.Add((box, text, mark));
        return cell;
    }

    /// <summary>
    /// Colours are set directly, not as dynamic resources, because a local value would outrank a dynamic resource and
    /// freeze the old state.
    /// </summary>
    private void Paint()
    {
        for (var i = 0; i < _items.Count; i++)
        {
            var on = i == Selected;
            var (box, text, mark) = _items[i];
            box.Stroke = new SolidColorBrush(on && !Tabs ? ThemeService.Res("Hair") : Colors.Transparent);
            box.BackgroundColor = on && !Tabs ? ThemeService.Res("Card") : Colors.Transparent;
            text.FontFamily = on ? "FigtreeSemiBold" : "Figtree";
            text.TextColor = ThemeService.Res(on || !Tabs ? "Ink" : "Soft");
            mark.IsVisible = on;
            SemanticProperties.SetDescription(box, on ? text.Text + ", " + T("selected") : text.Text);
        }
    }
}
