using VisaryNotes.App.Services;
using VisaryNotes.Core.Theming;
using static VisaryNotes.Core.Localization.L;

namespace VisaryNotes.App.Controls;

/// <summary>A page as it will look with the theme and text size that are set. It runs off the bottom, so it never changes its height.</summary>
public sealed class PagePreview : Border
{
    private readonly Label _title = new() { Text = T("Notes for Monday"), FontFamily = "LiterataSemiBold", LineBreakMode = LineBreakMode.TailTruncation };
    private readonly Label _text = new() { FontFamily = "Literata", LineHeight = 1.3 };

    public PagePreview()
    {
        double Space(string key) => ThemeCatalog.Token("space", key);
        HeightRequest = 184;
        StrokeThickness = ThemeCatalog.Token("border", "hairline");
        StrokeShape = Pressable.Corner;
        this.SetDynamicResource(StrokeProperty, "HairBrush");
        this.SetDynamicResource(BackgroundColorProperty, "Track");
        var page = new Border
        {
            Margin = new Thickness(Space("sp-6"), Space("sp-6"), Space("sp-6"), -Space("sp-2")),
            Padding = new Thickness(Space("sp-4"), Space("sp-3"), Space("sp-4"), 0),
            StrokeThickness = ThemeCatalog.Token("border", "hairline"),
            StrokeShape = Pressable.Corner,
            Content = new VerticalStackLayout { Spacing = Space("sp-1"), Children = { _title, _text } }
        };
        page.SetDynamicResource(StrokeProperty, "HairBrush");
        page.SetDynamicResource(BackgroundColorProperty, "Paper");
        _title.SetDynamicResource(Label.TextColorProperty, "Ink");
        Content = page;
        AutomationProperties.SetExcludedWithChildren(this, true);
        ThemeService.Follow(this, Paint);
    }

    public double TextSize
    {
        get;
        set
        {
            field = value;
            _title.FontSize = value * 1.3;
            _text.FontSize = value;
            Paint();
        }
    }

    private void Paint()
    {
        var ink = ThemeService.Res("Ink");
        Span Part(string text, Color? behind = null) => new() { Text = text, TextColor = ink, BackgroundColor = behind, FontFamily = "Literata", FontSize = TextSize };
        _text.FormattedText = new FormattedString
        {
            Spans = { Part(T("The roster is shared every Wednesday.") + " "), Part(T("Bring the signed form and two copies."), ThemeService.Res("Highlight")) }
        };
    }
}
