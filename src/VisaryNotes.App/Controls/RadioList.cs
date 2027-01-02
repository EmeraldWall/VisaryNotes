using Microsoft.Maui.Controls.Shapes;
using VisaryNotes.Core.Theming;
using static VisaryNotes.Core.Localization.L;

namespace VisaryNotes.App.Controls;

/// <summary>One choice out of up to five, each on its own line with a round button before it, as inside an open setting.</summary>
public sealed class RadioList : VerticalStackLayout
{
    private readonly List<(Pressable Row, Border Ring, View Dot, string Name)> _items = [];

    public event Action<int>? Chosen;

    public RadioList(IReadOnlyList<(string Name, string? Note)> items, int selected)
    {
        var size = ThemeCatalog.Token("size", "icon-setting");
        Padding = (Thickness)Application.Current!.Resources["InsetRowOut"];
        for (var i = 0; i < items.Count; i++)
        {
            var index = i;
            var (name, note) = items[i];
            var dot = new Ellipse { WidthRequest = size * 0.45, HeightRequest = size * 0.45, HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Center };
            dot.SetDynamicResource(Shape.FillProperty, "OnAccentBrush");
            var ring = new Border
            {
                WidthRequest = size, HeightRequest = size, VerticalOptions = LayoutOptions.Center,
                StrokeThickness = ThemeCatalog.Token("border", "hairline"), StrokeShape = new RoundRectangle { CornerRadius = size / 2 }, Content = dot
            };
            var text = new VerticalStackLayout { VerticalOptions = LayoutOptions.Center, Children = { new Label { Text = name, Style = (Style)Application.Current.Resources["Body"] } } };
            if (note is not null)
                text.Add(new Label { Text = note, Style = (Style)Application.Current.Resources["Note"] });
            var line = new Grid { ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star)], ColumnSpacing = ThemeCatalog.Token("space", "sp-3") };
            line.Add(ring, 0);
            line.Add(text, 1);
            var row = new Pressable(() =>
            {
                Mark(index);
                Chosen?.Invoke(index);
                return Task.CompletedTask;
            })
            {
                MinimumHeightRequest = ThemeCatalog.Token("size", "h-control"),
                // The round buttons stand below the name of the setting.
                Padding = new Thickness(SettingCard.TextEdge, ThemeCatalog.Token("space", "sp-1"), ThemeCatalog.Token("space", "sp-4"), ThemeCatalog.Token("space", "sp-1")),
                Content = line
            };
            _items.Add((row, ring, dot, note is null ? name : $"{name}, {note}"));
            Add(row);
        }
        Mark(selected);
    }

    private void Mark(int selected)
    {
        for (var i = 0; i < _items.Count; i++)
        {
            var (row, ring, dot, name) = _items[i];
            var on = i == selected;
            dot.IsVisible = on;
            ring.SetDynamicResource(Border.StrokeProperty, on ? "AccentBrush" : "LineBrush");
            ring.SetDynamicResource(BackgroundColorProperty, on ? "Accent" : "Clear");
            SemanticProperties.SetDescription(row, on ? name + ", " + T("selected") : name);
        }
    }
}
