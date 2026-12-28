namespace VisaryNotes.App.Controls;

/// <summary>A solid bar at the top or bottom of a page, with a thin line on the side of the content.</summary>
public class Bar : Grid
{
    private readonly BoxView _line = new() { HeightRequest = 1, InputTransparent = true, ZIndex = 1 };

    public Bar()
    {
        SetDynamicResource(BackgroundColorProperty, "Base");
        _line.SetDynamicResource(BoxView.ColorProperty, "Hair");
        AtTop = false;
        Children.Add(_line);
    }

    /// <summary>True for a bar at the top of a page, which has its line below.</summary>
    public bool AtTop
    {
        get;
        set
        {
            field = value;
            _line.VerticalOptions = value ? LayoutOptions.End : LayoutOptions.Start;
        }
    }

    public bool HasLine
    {
        get => _line.IsVisible;
        set => _line.IsVisible = value;
    }
}
