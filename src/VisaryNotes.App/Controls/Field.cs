using VisaryNotes.Core.Theming;

namespace VisaryNotes.App.Controls;

/// <summary>A text field: a thin outline with a stronger line below, which takes the accent while typing.</summary>
public sealed class Field : Border
{
    private readonly BoxView _line = new() { VerticalOptions = LayoutOptions.End, InputTransparent = true };

    public Field()
    {
        Padding = 0;
        StrokeThickness = 1;
        StrokeShape = Pressable.Corner;
        MinimumHeightRequest = ThemeCatalog.Token("size", "h-control");
        SetDynamicResource(StrokeProperty, "HairBrush");
        SetDynamicResource(BackgroundColorProperty, "Card");
        Show(false);
    }

    protected override void OnPropertyChanged(string? propertyName = null)
    {
        base.OnPropertyChanged(propertyName);
        if (propertyName != nameof(Content) || Content is not InputView entry)
            return;
        Content = null;
        var inset = (Thickness)Application.Current!.Resources["InsetButtonSmall"];
        // Several lines of text need air above and below; a single line is centred in the field.
        var air = entry is Editor ? ThemeCatalog.Token("space", "sp-2") : inset.Top;
        entry.Margin = new Thickness(inset.Left, air, inset.Right, air);
        entry.Focused += (_, _) => Show(true);
        entry.Unfocused += (_, _) => Show(false);
        Content = new Grid { Children = { entry, _line } };
    }

    private void Show(bool focused)
    {
        _line.HeightRequest = focused ? 2 : 1;
        _line.SetDynamicResource(BoxView.ColorProperty, focused ? "Accent" : "Line");
    }
}
