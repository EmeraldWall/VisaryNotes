using VisaryNotes.Core.Data;

namespace VisaryNotes.App.Controls;

/// <summary>
/// The note editor. On Android a handler styles Markdown in place while the syntax stays editable
/// (Platforms/Android/Handlers/MarkdownSpans.cs).
/// </summary>
public sealed class MarkdownEditor : Editor
{
    /// <summary>
    /// Changes one place in the text and puts the cursor, or a selection, somewhere. The rest of the text is left
    /// alone: setting the whole text again would lose the scroll position and the keyboard's state, and take long in a
    /// long note.
    /// </summary>
    public void Change(TextChange change, int cursor, int selected = 0)
    {
#if ANDROID
        if (Handler?.PlatformView is Android.Widget.EditText { EditableText: { } text } view && change.Start + change.Removed.Length <= text.Length())
        {
            text.Replace(change.Start, change.Start + change.Removed.Length, new Java.Lang.String(change.Inserted));
            var most = view.Length();
            view.SetSelection(Math.Clamp(cursor, 0, most), Math.Clamp(cursor + selected, 0, most));
            return;
        }
#endif
        Text = change.Apply(Text ?? "");
        CursorPosition = cursor;
        SelectionLength = selected;
    }

    /// <summary>The selected part of the text. MAUI's own properties lag behind the finger, so Android is asked.</summary>
    public (int Start, int Length) Selection
    {
        get
        {
#if ANDROID
            if (Handler?.PlatformView is Android.Widget.EditText view)
            {
                var (a, b) = (Math.Max(0, view.SelectionStart), Math.Max(0, view.SelectionEnd));
                return (Math.Min(a, b), Math.Abs(b - a));
            }
#endif
            return (CursorPosition, SelectionLength);
        }
    }
}
