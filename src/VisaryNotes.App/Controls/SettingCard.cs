using VisaryNotes.Core.Theming;

namespace VisaryNotes.App.Controls;

/// <summary>
/// One setting on a card: an icon, its name, a line about it, and either a control beside or below it or, when the card
/// itself can be tapped, an arrow.
/// </summary>
public sealed class SettingCard : Pressable
{
    private readonly Label _header = new();
    private readonly Label _note = new() { IsVisible = false };
    private readonly ContentView _icon = new() { VerticalOptions = LayoutOptions.Center };
    private readonly ContentView _beside = new() { VerticalOptions = LayoutOptions.Center };
    private readonly VerticalStackLayout _stack;

    public SettingCard()
    {
        ShowsPress = false;
        var resources = Application.Current!.Resources;
        Style = (Style)resources["CardBox"];
        _header.Style = (Style)resources["Body"];
        _header.LineBreakMode = LineBreakMode.WordWrap;
        _header.MaxLines = 2;
        _note.Style = (Style)resources["Note"];
        var row = new Grid
        {
            ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto)],
            ColumnSpacing = ThemeCatalog.Token("space", "sp-4"),
            MinimumHeightRequest = ThemeCatalog.Token("size", "h-control")
        };
        row.Add(_icon, 0);
        row.Add(new VerticalStackLayout { VerticalOptions = LayoutOptions.Center, Children = { _header, _note } }, 1);
        row.Add(_beside, 2);
        _stack = new VerticalStackLayout { Spacing = ThemeCatalog.Token("space", "sp-3"), Children = { row } };
        Content = _stack;
    }

    public string Icon { set => _icon.Content = Icons.Make(value); }

    public static readonly BindableProperty HeaderProperty = BindableProperty.Create(nameof(Header), typeof(string), typeof(SettingCard), "",
        propertyChanged: (b, _, value) => ((SettingCard)b)._header.Text = (string)value);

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
        });

    public string Note
    {
        get => (string)GetValue(NoteProperty);
        set => SetValue(NoteProperty, value);
    }

    public View? Beside { set => _beside.Content = value; }

    public View? Below
    {
        set
        {
            if (value is not null)
                _stack.Add(value);
        }
    }

    /// <summary>Makes the whole card a button and gives it the arrow that says so.</summary>
    public void OnTap(Func<Task> run)
    {
        ShowsPress = true;
        _beside.Content = Icons.Make(Icons.Forward, "Soft");
        GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(async () => await run()) });
    }
}
