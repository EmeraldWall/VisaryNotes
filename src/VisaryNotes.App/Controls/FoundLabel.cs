using VisaryNotes.App.Services;
using VisaryNotes.Core.Data;

namespace VisaryNotes.App.Controls;

/// <summary>A line of text with the words somebody searched for marked by the highlighter.</summary>
public sealed class FoundLabel : Label
{
    public static readonly BindableProperty LineProperty = BindableProperty.Create(nameof(Line), typeof(string), typeof(FoundLabel), "", propertyChanged: Changed);
    public static readonly BindableProperty QueryProperty = BindableProperty.Create(nameof(Query), typeof(string), typeof(FoundLabel), "", propertyChanged: Changed);

    public string Line
    {
        get => (string)GetValue(LineProperty);
        set => SetValue(LineProperty, value);
    }

    public string Query
    {
        get => (string)GetValue(QueryProperty);
        set => SetValue(QueryProperty, value);
    }

    private static void Changed(BindableObject bindable, object was, object now)
    {
        var label = (FoundLabel)bindable;
        if (label.Query.Length == 0)
        {
            label.Text = label.Line;
            return;
        }
        var text = new FormattedString();
        foreach (var (piece, found) in FoundWords.Pieces(label.Line, label.Query))
        {
            var span = new Span { Text = piece, FontFamily = label.FontFamily, FontSize = label.FontSize };
            if (found)
            {
                span.BackgroundColor = ThemeService.Res("Highlight");
                span.TextColor = ThemeService.Res("Ink");
            }
            text.Spans.Add(span);
        }
        label.FormattedText = text;
    }
}
