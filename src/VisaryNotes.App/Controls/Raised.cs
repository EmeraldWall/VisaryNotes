using VisaryNotes.Core.Theming;

namespace VisaryNotes.App.Controls;

/// <summary>
/// A surface above the page: a thin outline and the system's own shadow (Platforms/Android/Handlers/Raise.cs).
/// </summary>
public sealed class Raised : Border
{
    public Raised()
    {
        StrokeThickness = 1;
        StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = ThemeCatalog.Token("radius", "r-2") };
        SetDynamicResource(StrokeProperty, "HairBrush");
        SetDynamicResource(BackgroundColorProperty, "Card");
    }
}
