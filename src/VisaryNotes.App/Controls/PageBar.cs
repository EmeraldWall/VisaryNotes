using VisaryNotes.Core.Theming;
using static VisaryNotes.Core.Localization.L;

namespace VisaryNotes.App.Controls;

/// <summary>The top of every page: a back button, the page's title with a quiet line below it, and up to two actions.</summary>
public sealed class PageBar : Bar
{
    private readonly Label _title = new();
    private readonly Label _caption = new() { IsVisible = false };
    private readonly Pressable _back;
    private readonly ContentView _trailing = new() { VerticalOptions = LayoutOptions.Center };
    private readonly Grid _row;

    public PageBar()
    {
        AtTop = true;
        MinimumHeightRequest = ThemeCatalog.Token("size", "h-strip");
        var resources = Application.Current!.Resources;
        _title.Style = (Style)resources["PageTitle"];
        SemanticProperties.SetHeadingLevel(_title, SemanticHeadingLevel.Level1);
        _caption.Style = (Style)resources["Caption"];
        _back = Pressable.Quiet(Icons.Make(Icons.Back), T("Back"), () => _ = Back());
        _row = new Grid
        {
            ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto)],
            ColumnSpacing = ThemeCatalog.Token("space", "sp-1")
        };
        _row.Add(_back, 0);
        _row.Add(new VerticalStackLayout { VerticalOptions = LayoutOptions.Center, Children = { _title, _caption } }, 1);
        _row.Add(_trailing, 2);
        Children.Add(_row);
        HasBack = true;
    }

    public static readonly BindableProperty TitleProperty = BindableProperty.Create(nameof(Title), typeof(string), typeof(PageBar), "",
        propertyChanged: (b, _, value) => ((PageBar)b)._title.Text = (string)value);

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    /// <summary>What a glance should tell, such as a count or how far the reader is.</summary>
    public string Caption
    {
        get => _caption.Text ?? "";
        set
        {
            _caption.Text = value;
            _caption.IsVisible = value.Length > 0;
        }
    }

    /// <summary>The Library is where the app starts, so it has no back button.</summary>
    public bool HasBack
    {
        get => _back.IsVisible;
        set
        {
            _back.IsVisible = value;
            _row.Padding = (Thickness)Application.Current!.Resources[value ? "InsetStripBack" : "InsetStrip"];
        }
    }

    /// <summary>A file name is longer than a page title and is not one, so it is set smaller.</summary>
    public bool IsFileName
    {
        get;
        set
        {
            field = value;
            _title.Style = (Style)Application.Current!.Resources[value ? "Strong" : "PageTitle"];
            _title.LineBreakMode = value ? LineBreakMode.MiddleTruncation : LineBreakMode.TailTruncation;
        }
    }

    public View? Trailing
    {
        get => _trailing.Content;
        set => _trailing.Content = value;
    }

    /// <summary>Asked before the page is left with the back button. True when the page deals with it itself.</summary>
    public Func<bool>? Leaving { get; set; }

    private async Task Back()
    {
        if (Leaving?.Invoke() == true)
            return;
        for (Element? e = this; e is not null; e = e.Parent)
            if (e is Page page)
            {
                await Go.BackAsync(page);
                return;
            }
    }
}
