using VisaryNotes.Core.Documents;
using VisaryNotes.Core.Theming;
using static VisaryNotes.Core.Localization.L;

namespace VisaryNotes.App.Controls;

/// <summary>
/// Bold, italic and underline for a text being typed. They work on the selected words, or on the whole text when none
/// are selected, and the field shows the result.
/// </summary>
public sealed class LookButtons : HorizontalStackLayout
{
    private readonly Editor _editor;
    private readonly List<(Pressable Button, LetterLook Look, string Name)> _buttons = [];

    public LookButtons(Editor editor, LetterLook[] looks)
    {
        _editor = editor;
        Looks = looks;
        Spacing = ThemeCatalog.Token("space", "sp-1");
        // The first icon stands on the same line as the text and icons above and below it.
        Margin = new Thickness(-ThemeCatalog.Token("space", "sp-3"), 0, 0, 0);
        Add(Icons.Bold, LetterLook.Bold, T("Bold"));
        Add(Icons.Italic, LetterLook.Italic, T("Italic"));
        Add(Icons.Underline, LetterLook.Underline, T("Underline"));
        editor.Loaded += (_, _) =>
        {
            Write();
            Show();
        };
        editor.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(Editor.CursorPosition) or nameof(Editor.SelectionLength) or nameof(Editor.Text) && editor.IsLoaded)
                Show();
        };
    }

    /// <summary>How each letter of the text looks.</summary>
    public LetterLook[] Looks { get; private set; }

    private void Add(string icon, LetterLook look, string name)
    {
        var button = Pressable.Quiet(Icons.Make(icon), name, () => Switch(look));
        _buttons.Add((button, look, name));
        Children.Add(button);
    }

    /// <summary>The letters a button works on.</summary>
    private (int From, int To) Chosen()
    {
        var length = Looks.Length;
        var from = Math.Clamp(_editor.CursorPosition, 0, length);
        return _editor.SelectionLength > 0 ? (from, Math.Min(length, from + _editor.SelectionLength)) : (0, length);
    }

    private void Switch(LetterLook look)
    {
        Read();
        var (from, to) = Chosen();
        var on = !Looks[from..to].All(l => (l & look) != 0);
        for (var i = from; i < to; i++)
            Looks[i] = on ? Looks[i] | look : Looks[i] & ~look;
        Write();
        Show();
    }

    private void Show()
    {
        Read();
        var (from, to) = Chosen();
        foreach (var (button, look, name) in _buttons)
        {
            var on = to > from && Looks[from..to].All(l => (l & look) != 0);
            button.Mark(on);
            SemanticProperties.SetDescription(button, on ? name + ", " + T("selected") : name);
        }
    }

#if ANDROID
    // The field itself carries the looks along while the person types, pastes and deletes.

    private Android.Text.IEditable? Field => (_editor.Handler?.PlatformView as Android.Widget.EditText)?.EditableText;

    private void Write()
    {
        if (Field is not { } field)
            return;
        foreach (var span in Spans(field))
            field.RemoveSpan(span);
        var length = Math.Min(field.Length(), Looks.Length);
        foreach (var (_, look, _) in _buttons)
            for (var i = 0; i < length; i++)
            {
                var from = i;
                while (i < length && (Looks[i] & look) != 0)
                    i++;
                if (i > from)
                    field.SetSpan(look == LetterLook.Underline ? new Android.Text.Style.UnderlineSpan() : new Android.Text.Style.StyleSpan(look == LetterLook.Bold ? Android.Graphics.TypefaceStyle.Bold : Android.Graphics.TypefaceStyle.Italic),
                        from, i, Android.Text.SpanTypes.ExclusiveInclusive);
            }
    }

    private void Read()
    {
        if (Field is not { } field)
            return;
        var looks = new LetterLook[field.Length()];
        foreach (var span in Spans(field))
        {
            var look = span is Android.Text.Style.StyleSpan style
                ? (style.Style.HasFlag(Android.Graphics.TypefaceStyle.Bold) ? LetterLook.Bold : 0) | (style.Style.HasFlag(Android.Graphics.TypefaceStyle.Italic) ? LetterLook.Italic : 0)
                : LetterLook.Underline;
            for (var i = Math.Max(0, field.GetSpanStart(span)); i < Math.Min(looks.Length, field.GetSpanEnd(span)); i++)
                looks[i] |= look;
        }
        Looks = looks;
    }

    /// <summary>The keyboard underlines the word being typed. That is not part of the text.</summary>
    private static IEnumerable<Java.Lang.Object> Spans(Android.Text.IEditable field) =>
        (field.GetSpans(0, field.Length(), Java.Lang.Class.FromType(typeof(Android.Text.Style.CharacterStyle))) ?? [])
        .Where(s => s is Android.Text.Style.StyleSpan or Android.Text.Style.UnderlineSpan && (field.GetSpanFlags(s) & Android.Text.SpanTypes.Composing) == 0);
#else
    private void Write()
    {
    }

    private void Read()
    {
    }
#endif
}
