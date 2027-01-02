using VisaryNotes.App.Services;
using VisaryNotes.Core.Theming;

namespace VisaryNotes.App.Controls;

public sealed record BarAction(string Icon, string Label, Func<Task> Run, bool IsPrimary = false);

/// <summary>
/// A page's main actions, in one bar at the bottom where the thumb is. Each has its name below its icon; the primary
/// one is filled with the accent and sits on the side of the user's hand.
/// </summary>
public sealed class CommandBar : Bar
{
    private readonly Grid _row = new();

    public CommandBar()
    {
        _row.Padding = (Thickness)Application.Current!.Resources["InsetBar"];
        _row.ColumnSpacing = ThemeCatalog.Token("space", "sp-2");
        Children.Add(_row);
    }

    public void SetActions(params BarAction[] actions)
    {
        var hand = IPlatformApplication.Current!.Services.GetRequiredService<SettingsService>().Hand;
        var primary = actions.Where(a => a.IsPrimary);
        var others = actions.Where(a => !a.IsPrimary).ToList();
        var ordered = hand switch
        {
            Handedness.Left => primary.Concat(others),
            Handedness.Right => others.Concat(primary),
            _ => others.Take(others.Count / 2).Concat(primary).Concat(others.Skip(others.Count / 2))
        };
        _row.Clear();
        _row.ColumnDefinitions.Clear();
        foreach (var a in ordered)
        {
            // The primary action has its name beside its icon, not below it, so it needs more of the width.
            // Among many it takes just what it needs, and the others share the rest.
            _row.ColumnDefinitions.Add(new ColumnDefinition(!a.IsPrimary ? GridLength.Star : actions.Length > 3 ? GridLength.Auto : new GridLength(1.6, GridUnitType.Star)));
            _row.Add(a.IsPrimary ? Primary(a) : Button(a.Icon, a.Label, a.Run), _row.ColumnDefinitions.Count - 1);
        }
    }

    private static Pressable Primary(BarAction a)
    {
        var button = new Pressable(a.Run)
        {
            Style = (Style)Application.Current!.Resources["AccentButton"],
            VerticalOptions = LayoutOptions.Center,
            Content = new HorizontalStackLayout
            {
                Spacing = ThemeCatalog.Token("space", "sp-2"),
                HorizontalOptions = LayoutOptions.Center,
                Children = { Icons.Make(a.Icon, "OnAccent"), new Label { Text = a.Label, Style = (Style)Application.Current.Resources["AccentButtonText"] } }
            }
        };
        SemanticProperties.SetDescription(button, a.Label);
        return button;
    }

    /// <summary>An icon with its name below it.</summary>
    public static Pressable Button(string icon, string label, Func<Task> run)
    {
        var button = new Pressable(run)
        {
            MinimumHeightRequest = ThemeCatalog.Token("size", "h-control"),
            MinimumWidthRequest = ThemeCatalog.Token("size", "h-primary"),
            Content = new VerticalStackLayout
            {
                VerticalOptions = LayoutOptions.Center,
                Children =
                {
                    Icons.Make(icon),
                    new Label { Text = label, Style = (Style)Application.Current!.Resources["Caption"], HorizontalTextAlignment = TextAlignment.Center }
                }
            }
        };
        SemanticProperties.SetDescription(button, label);
        return button;
    }
}
