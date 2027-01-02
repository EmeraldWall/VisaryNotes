using VisaryNotes.Core.Theming;

namespace VisaryNotes.App.Controls;

/// <summary>
/// One setting, built as the settings of Windows are: an icon, its name with a line about it, and on the right what it is
/// set to or the button that does it. A card with choices opens below itself. Measures follow the SettingsCard and
/// SettingsExpander of Microsoft's Windows Community Toolkit.
/// </summary>
public sealed class SettingCard : Border
{
    private readonly Head _head;
    private readonly Label _header = new();
    private readonly Label _note = new() { IsVisible = false };
    private readonly Label _value = new() { IsVisible = false };
    private readonly ContentView _icon = new();
    private readonly ContentView _trailing = new() { VerticalOptions = LayoutOptions.Center, IsVisible = false };
    private readonly ContentView _below = new() { IsVisible = false };
    private Func<Task>? _tap;
    private Label? _arrow;

    /// <summary>The choices have just come into view, so the page can scroll to them.</summary>
    public event EventHandler? Opened;

    public SettingCard()
    {
        var resources = Application.Current!.Resources;
        StrokeThickness = ThemeCatalog.Token("border", "hairline");
        StrokeShape = Pressable.Corner;
        this.SetDynamicResource(StrokeProperty, "HairBrush");
        this.SetDynamicResource(BackgroundColorProperty, "Card");

        _header.Style = (Style)resources["Body"];
        _header.LineBreakMode = LineBreakMode.WordWrap;
        _header.MaxLines = 2;
        _note.Style = (Style)resources["Note"];
        _value.Style = (Style)resources["Note"];
        _value.VerticalOptions = LayoutOptions.Center;
        _value.HorizontalTextAlignment = TextAlignment.End;
        _value.MaximumWidthRequest = 132;

        var row = new Grid
        {
            ColumnDefinitions = [new(ThemeCatalog.Token("size", "icon")), new(GridLength.Star), new(GridLength.Auto), new(GridLength.Auto)],
            ColumnSpacing = ThemeCatalog.Token("space", "sp-4")
        };
        row.Add(_icon, 0);
        row.Add(new VerticalStackLayout { VerticalOptions = LayoutOptions.Center, Children = { _header, _note } }, 1);
        row.Add(_value, 2);
        row.Add(_trailing, 3);
        _head = new Head(() => _tap?.Invoke() ?? Task.CompletedTask)
        {
            MinimumHeightRequest = ThemeCatalog.Token("size", "h-setting"),
            Padding = (Thickness)resources["InsetCard"],
            Content = row
        };
        Content = new VerticalStackLayout { Children = { _head, _below } };
    }

    /// <summary>How far the text of a card stands from its edge. What belongs to a choice starts there too.</summary>
    public static double TextEdge => 2 * ThemeCatalog.Token("space", "sp-4") + ThemeCatalog.Token("size", "icon");

    public string Icon
    {
        set
        {
            var icon = Icons.Make(value);
            icon.FontSize = ThemeCatalog.Token("size", "icon-setting");
            _icon.Content = icon;
        }
    }

    /// <summary>A picture in place of the icon.</summary>
    public View Picture { set => _icon.Content = value; }

    public static readonly BindableProperty HeaderProperty = BindableProperty.Create(nameof(Header), typeof(string), typeof(SettingCard), "",
        propertyChanged: (b, _, value) =>
        {
            ((SettingCard)b)._header.Text = (string)value;
            ((SettingCard)b).Describe();
        });

    public string Header
    {
        get => (string)GetValue(HeaderProperty);
        set => SetValue(HeaderProperty, value);
    }

    public static readonly BindableProperty NoteProperty = BindableProperty.Create(nameof(Note), typeof(string), typeof(SettingCard), "",
        propertyChanged: (b, _, value) =>
        {
            ((SettingCard)b)._note.Text = (string)value;
            ((SettingCard)b)._note.IsVisible = ((string)value).Length > 0;
            ((SettingCard)b).Describe();
        });

    public string Note
    {
        get => (string)GetValue(NoteProperty);
        set => SetValue(NoteProperty, value);
    }

    /// <summary>What the setting is now.</summary>
    public string Value
    {
        get => _value.Text ?? "";
        set
        {
            _value.Text = value;
            _value.IsVisible = value.Length > 0;
            Describe();
        }
    }

    /// <summary>A control that is always in sight below the name.</summary>
    public View Below
    {
        set
        {
            _below.Content = value;
            _below.Padding = (Thickness)Application.Current!.Resources["InsetSettingBelow"];
            _below.IsVisible = true;
        }
    }

    /// <summary>A button on the right, for something that happens at once.</summary>
    public void Act(string label, Func<Task> run) => Trail(Button(label, run));

    public static Pressable Button(string label, Func<Task> run)
    {
        var resources = Application.Current!.Resources;
        var button = new Pressable(run)
        {
            Style = (Style)resources["StandardButton"],
            Content = new Label { Text = label, Style = (Style)resources["ButtonText"] }
        };
        SemanticProperties.SetDescription(button, label);
        return button;
    }

    /// <summary>The whole card leads somewhere: to a page of the app, or out of it to a page of the phone.</summary>
    public void Lead(Func<Task> run, bool outside = false)
    {
        Trail(Arrow(outside ? Icons.Open : Icons.Forward));
        Answer(run);
    }

    /// <summary>The card opens to show more, and closes again.</summary>
    public void Expand(View content)
    {
        var line = new BoxView { HeightRequest = ThemeCatalog.Token("border", "hairline") };
        line.SetDynamicResource(BoxView.ColorProperty, "Hair");
        _below.Content = new VerticalStackLayout { Children = { line, content } };
        _arrow = Arrow(Icons.Down);
        Trail(_arrow);
        Answer(ToggleAsync);
    }

    private async Task ToggleAsync()
    {
        var open = !_below.IsVisible;
        _below.Opacity = open ? 0 : 1;
        _below.IsVisible = open;
        if (open)
            Opened?.Invoke(this, EventArgs.Empty);
        await Task.WhenAll(_arrow!.RotateToAsync(open ? 180 : 0, Motion.Fast, Motion.Curve), open ? _below.FadeToAsync(1, Motion.Fast) : Task.CompletedTask);
    }

    private static Label Arrow(string icon)
    {
        var arrow = Icons.Make(icon, "Soft");
        arrow.FontSize = ThemeCatalog.Token("size", "icon-setting");
        return arrow;
    }

    private void Trail(View view)
    {
        _trailing.Content = view;
        _trailing.IsVisible = true;
    }

    private void Answer(Func<Task> run)
    {
        _tap = run;
        _head.Answers = true;
        Describe();
    }

    /// <summary>A card that can be tapped is read out as one thing.</summary>
    private void Describe()
    {
        if (_tap is not null)
            SemanticProperties.SetDescription(_head, string.Join(", ", new[] { Header, Value, Note }.Where(t => t.Length > 0)));
    }

    private sealed class Head : Pressable
    {
        public Head(Func<Task> run) : base(run) => ShowsPress = false;

        public bool Answers { set => ShowsPress = value; }
    }
}
