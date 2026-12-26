namespace VisaryNotes.Core.Data;

/// <summary>One change to a text: at Start, Removed was replaced by Inserted.</summary>
public readonly record struct TextChange(int Start, string Removed, string Inserted)
{
    public TextChange Reverse() => new(Start, Inserted, Removed);

    /// <summary>The smallest single change that turns one text into another.</summary>
    public static TextChange Between(string before, string after)
    {
        var start = 0;
        var most = Math.Min(before.Length, after.Length);
        while (start < most && before[start] == after[start])
            start++;
        var end = 0;
        while (end < most - start && before[^(end + 1)] == after[^(end + 1)])
            end++;
        return new TextChange(start, before[start..(before.Length - end)], after[start..(after.Length - end)]);
    }

    public string Apply(string text) => string.Concat(text.AsSpan(0, Start), Inserted, text.AsSpan(Start + Removed.Length));
}

/// <summary>
/// Undo and redo for the note editor. Every change to the text is recorded, whoever makes it: typing, the keyboard's
/// corrections, the toolbar or a ticked box. Typing is grouped so one undo takes back a word, not a letter.
/// </summary>
public sealed class EditHistory
{
    private const int MaxSteps = 500;
    private static readonly TimeSpan Pause = TimeSpan.FromSeconds(1.5);

    private readonly LinkedList<TextChange> _done = new();
    private readonly Stack<TextChange> _undone = new();
    private readonly Func<DateTime> _clock;
    private DateTime _last;
    private bool _sealed = true;

    public EditHistory(string text, Func<DateTime>? clock = null)
    {
        Text = text;
        _clock = clock ?? (() => DateTime.UtcNow);
    }

    /// <summary>The text as the history knows it.</summary>
    public string Text { get; private set; }

    public bool CanUndo => _done.Count > 0;
    public bool CanRedo => _undone.Count > 0;

    /// <summary>Records the text after a change. Does nothing when it is the text already known, as after an undo.</summary>
    public void Record(string text)
    {
        if (text == Text)
            return;
        var change = TextChange.Between(Text, text);
        Text = text;
        _undone.Clear();
        var now = _clock();
        if (!_sealed && now - _last < Pause && _done.Last is { } last && Join(last.Value, change) is { } joined)
            last.Value = joined;
        else
            _done.AddLast(change);
        if (_done.Count > MaxSteps)
            _done.RemoveFirst();
        _last = now;
        _sealed = false;
    }

    /// <summary>Ends the current group, so what comes next is undone on its own.</summary>
    public void Seal() => _sealed = true;

    /// <summary>Takes back the last step and returns the change to make to the text, or null.</summary>
    public TextChange? Undo()
    {
        if (_done.Last is not { } last)
            return null;
        _done.RemoveLast();
        _undone.Push(last.Value);
        return Make(last.Value.Reverse());
    }

    public TextChange? Redo()
    {
        if (!_undone.TryPop(out var change))
            return null;
        _done.AddLast(change);
        return Make(change);
    }

    private TextChange Make(TextChange change)
    {
        Text = change.Apply(Text);
        _sealed = true;
        return change;
    }

    private static TextChange? Join(TextChange a, TextChange b)
    {
        // Typing on: letters after letters. A space or a new line ends the word, and with it the step.
        if (b.Removed.Length == 0 && b.Start == a.Start + a.Inserted.Length && a.Inserted.Length > 0
            && !(char.IsWhiteSpace(a.Inserted[^1]) && !char.IsWhiteSpace(b.Inserted[0])) && !b.Inserted.Contains('\n'))
            return a with { Inserted = a.Inserted + b.Inserted };
        // Deleting back: one letter after another with nothing typed between.
        if (b.Inserted.Length == 0 && a.Inserted.Length == 0 && b.Start + b.Removed.Length == a.Start && b.Removed.Length == 1)
            return new TextChange(b.Start, b.Removed + a.Removed, "");
        // The keyboard rewrites the word it is composing: the new change lies inside what was just typed.
        if (b.Start >= a.Start && b.Start + b.Removed.Length <= a.Start + a.Inserted.Length && b.Removed.Length > 0 && !b.Inserted.Contains('\n'))
        {
            var at = b.Start - a.Start;
            return a with { Inserted = a.Inserted[..at] + b.Inserted + a.Inserted[(at + b.Removed.Length)..] };
        }
        return null;
    }
}

public static class TextCount
{
    /// <summary>
    /// Words in a note, without its Markdown marks. Counts straight through the text: it runs after every pause in
    /// typing, where turning the whole note into plain text first held up the keyboard on long notes.
    /// </summary>
    public static int Words(string text)
    {
        var count = 0;
        var i = 0;
        while (i < text.Length)
        {
            while (i < text.Length && char.IsWhiteSpace(text[i]))
                i++;
            var start = i;
            var real = false;
            while (i < text.Length && !char.IsWhiteSpace(text[i]))
                real |= char.IsLetterOrDigit(text[i++]);
            var word = text.AsSpan(start, i - start);
            if (real && word is not ("[x]" or "[X]"))
                count++;
        }
        return count;
    }
}
