using VisaryNotes.App.Controls;
using VisaryNotes.App.Services;
using VisaryNotes.Core.Data;
using VisaryNotes.Core.Rendering;
using VisaryNotes.Core.Theming;
using static VisaryNotes.Core.Localization.L;

namespace VisaryNotes.App.Pages;

/// <summary>
/// A note, read or written. Saved notes open to read, with Edit as the main action, so a
/// note is not a text field the moment it is opened; new notes open to write. Autosaves while writing.
/// </summary>
public partial class EditorPage : ContentPage, IQueryAttributable
{
    private readonly LibraryRepository _repo;
    private readonly SettingsService _settings;
    private readonly ThemeService _themes;
    private readonly SemaphoreSlim _saving = new(1);
    private Note _note = new() { Body = "" };
    private EditHistory _history = new("");
    private Pressable _undo = null!, _redo = null!;
    private CancellationTokenSource? _saveDelay;
    private Window? _window;
    private bool _loaded;
    private WebChrome? _chromeSync;
    private WebView? _preview;

    public EditorPage(LibraryRepository repo, SettingsService settings, ThemeService themes)
    {
        _repo = repo;
        _settings = settings;
        _themes = themes;
        InitializeComponent();

        BuildToolbar();
        Body.TextChanged += (_, e) => OnTextChanged(e.NewTextValue ?? "");
        Dock.SizeChanged += (_, _) =>
        {
            // The text starts below the strip and ends above the pill and toolbar, so no bar covers it at rest.
            var side = ThemeCatalog.Token("space", "sp-6");
            Body.Margin = new Thickness(side, ThemeCatalog.Token("size", "h-strip") + ThemeCatalog.Token("space", "sp-4"), side, Dock.Height);
        };
        BuildPill();
    }

    private bool _openedToRead;

    /// <summary>What a new checklist starts with. Left as it is, there is nothing to save.</summary>
    private string? _template;

    public async void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        // Shell applies the same query again when the user comes back from another page.
        if (_loaded)
            return;
        if (query.TryGetValue("note", out var raw) && int.TryParse(raw?.ToString(), out var id) && await _repo.GetNoteAsync(id) is { } note)
            _note = note;
        else if (query.TryGetValue("text", out var shared) && shared is string sharedText)
            _note = new Note { Body = sharedText };
        else if (query.TryGetValue("template", out var t) && t?.ToString() == "checklist")
            _note = new Note { Body = _template = $"# {T("Checklist")}\n\n- [ ] " };
        else
            _note = new Note { Body = "# " };

        // Notes brought in from a computer can hold Windows line ends, which Android's editor counts differently.
        _note.Body = _note.Body.ReplaceLineEndings("\n");
        _history = new EditHistory(_note.Body);
        Body.Text = _note.Body;
        _loaded = true;
        ShowHistory();
        SaveState.Text = _note.Id == 0 ? T("New note") : Status(T("Saved"));
        if (_note.Id != 0 && query.TryGetValue("mode", out var mode) && mode?.ToString() == "view")
        {
            _openedToRead = true;
            await ShowPreviewAsync();
            return;
        }
        // Shell hands over the query before the page is on screen, and a field that is not there yet cannot take focus.
        if (Body.IsLoaded)
            StartWriting();
        else
            Body.Loaded += OnBodyLoaded;
    }

    private void OnBodyLoaded(object? sender, EventArgs e)
    {
        Body.Loaded -= OnBodyLoaded;
        Dispatcher.Dispatch(StartWriting);
    }

    private void StartWriting()
    {
        Body.Focus();
        Body.CursorPosition = Body.Text?.Length ?? 0;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _window = Window;
        if (_window is not null)
            _window.Deactivated += OnWindowDeactivated;
    }

    protected override async void OnDisappearing()
    {
        base.OnDisappearing();
        if (_window is not null)
            _window.Deactivated -= OnWindowDeactivated;
        _window = null;
        await SaveAsync();
    }

    /// <summary>The phone may end the app at any moment once it is not in front, so nothing waits for the autosave.</summary>
    private async void OnWindowDeactivated(object? sender, EventArgs e) => await SaveAsync();

    /// <summary>Preview, or Edit while previewing, is the main action; Share is used less often.</summary>
    private void BuildPill()
    {
        var previewing = PreviewHost.IsVisible;
        Pill.SetActions(
        [
            new PillAction(Icons.Back, T("Back to Library"), () => Go.BackAsync(this)),
            new PillAction(previewing ? Icons.Edit : Icons.Preview, previewing ? T("Edit") : T("Preview"), TogglePreviewAsync, IsPrimary: true),
            new PillAction(Icons.Share, T("Share"), ShareAsync)
        ]);
    }

    private void BuildToolbar()
    {
        Pressable Add(string label, string glyphOrIcon, Action apply, bool isIcon = false)
        {
            var button = Pressable.Tool(isIcon ? Icons.Make(glyphOrIcon) : Pressable.Glyph(glyphOrIcon), label, apply);
            Toolbar.Add(button);
            return button;
        }

        _undo = Add(T("Undo"), Icons.Undo, () => Step(_history.Undo()), isIcon: true);
        _redo = Add(T("Redo"), Icons.Redo, () => Step(_history.Redo()), isIcon: true);
        Add(T("Checklist"), Icons.Check, () => LinePrefix("- [ ] "), isIcon: true);
        Add(T("Bold"), "B", () => Wrap("**"));
        Add(T("Heading"), "H", () => LinePrefix("## "));
        Add(T("Bulleted list"), "•", () => LinePrefix("- "));
        Add(T("Remind me"), Icons.Alarm, () => _ = RemindAsync(), isIcon: true);
        Add(T("Quote"), Icons.Quote, () => LinePrefix("> "), isIcon: true);
        Add(T("Italic"), "I", () => Wrap("*"));
        Add(T("Link"), Icons.Link, () => Wrap("[", "](https://)"), isIcon: true);
        Add(T("Code"), "{ }", () => Wrap("`"));
        ShowHistory();
    }

    // Editing

    private void OnTextChanged(string text)
    {
        if (!_loaded || text == _history.Text)
            return;
        var change = TextChange.Between(_history.Text, text);
        _history.Record(text);
        ShowHistory();
        ScheduleSave();
        // After the change that is going on: Android does not allow another one inside it.
        if (change is { Inserted: "\n", Removed: "" } && ListTyping.AfterNewLine(text, change.Start + 1) is { } next)
            Dispatcher.Dispatch(() =>
            {
                if (Body.Text == text)
                    Body.Change(next, next.Start + next.Inserted.Length);
            });
    }

    /// <summary>Makes a change of the app's own, which is one step to undo.</summary>
    private void Change(TextChange change, int cursor, int selected = 0)
    {
        _history.Seal();
        Body.Change(change, cursor, selected);
        _history.Seal();
        Body.Focus();
    }

    private void Step(TextChange? change)
    {
        if (change is { } c)
            Body.Change(c, c.Start + c.Inserted.Length);
        ShowHistory();
        ScheduleSave();
    }

    private void ShowHistory()
    {
        _undo.Opacity = _history.CanUndo ? 1 : 0.35;
        _redo.Opacity = _history.CanRedo ? 1 : 0.35;
    }

    private void Wrap(string open, string? close = null)
    {
        close ??= open;
        var (start, length) = Body.Selection;
        var selected = (Body.Text ?? "").Substring(start, length);
        Change(new TextChange(start, selected, open + selected + close), start + open.Length, length);
    }

    private void LinePrefix(string prefix)
    {
        var (start, length) = Body.Selection;
        var (change, at, selected) = ListTyping.Mark(Body.Text ?? "", start, length, prefix);
        Change(change, at, selected);
    }

    /// <summary>Puts a new version of the whole note in place by changing only what differs.</summary>
    private void Replace(string text, int? cursor = null)
    {
        var change = TextChange.Between(Body.Text ?? "", text);
        _history.Seal();
        Body.Change(change, cursor ?? change.Start + change.Inserted.Length);
        _history.Seal();
    }

    /// <summary>
    /// Gives the task on the cursor's line a reminder time, or changes or removes it. A line
    /// that is not a task yet becomes one. The time is written into the note as "(@2026-10-23 14:00)".
    /// </summary>
    private async Task RemindAsync()
    {
        var text = Body.Text ?? "";
        var line = text.AsSpan(0, Body.Selection.Start).Count('\n');
        var task = NoteTasks.Parse(text).FirstOrDefault(t => t.Line == line);
        var label = task?.Text ?? text.Split('\n')[line].Trim().TrimStart('-', '*', '+', ' ', '#', '>');
        Body.PutAway();
        if (await ReminderService.AskAsync(this, label, task is null ? null : NoteTasks.ReminderAt(task), Dock) is { } when)
        {
            var changed = NoteTasks.SetDue(text, line, when.At);
            var lines = changed.Split('\n');
            // The task of a heading is a new line below it.
            var last = lines.Length > text.AsSpan().Count('\n') + 1 ? line + 2 : line + 1;
            Replace(changed, lines.Take(last).Sum(l => l.Length + 1) - 1);
            await SaveAsync();
        }
        Body.Focus();
    }

    // Saving

    private void ScheduleSave()
    {
        SaveState.Text = T("Editing");
        _saveDelay?.Cancel();
        var token = (_saveDelay = new CancellationTokenSource()).Token;
        Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(800), async () =>
        {
            if (!token.IsCancellationRequested)
                await SaveAsync();
        });
    }

    /// <summary>Save state with a word count, as writing apps show, so progress is visible at a glance.</summary>
    private string Status(string state)
    {
        var words = TextCount.Words(Body.Text ?? "");
        return words == 0 ? state : $"{state} · {N(words, "1 word", "{0} words")}";
    }

    private async Task SaveAsync()
    {
        if (!_loaded)
            return;
        _saveDelay?.Cancel();
        // One at a time: two saves of a new note at once would make two notes.
        await _saving.WaitAsync();
        try
        {
            var body = Body.Text ?? "";
            if (body == _note.Body && _note.Id != 0)
            {
                SaveState.Text = Status(T("Saved"));
                return;
            }
            if (_note.Id == 0 && (body == _template || string.IsNullOrWhiteSpace(body.Trim('#', ' ', '\n'))))
                return;
            var before = _note.Body;
            _note.Body = body;
            try
            {
                await _repo.SaveNoteAsync(_note);
            }
            catch (Exception)
            {
                _note.Body = before;
                SaveState.Text = T("Not saved");
                _ = Notice.ShowAsync(this, T("The note could not be saved. Check that the phone has free space."), T("Try again"), SaveAsync, Dock);
                return;
            }
            if (Body.Text == body)
                SaveState.Text = Status(T("Saved"));
            // Only notes that have or had a reminder time can change what is scheduled.
            if (before.Contains("(@", StringComparison.Ordinal) || body.Contains("(@", StringComparison.Ordinal))
                await ReminderService.RescheduleAsync();
        }
        finally
        {
            _saving.Release();
        }
    }

    // Reading

    private async Task TogglePreviewAsync()
    {
        if (!PreviewHost.IsVisible)
        {
            await ShowPreviewAsync();
            return;
        }
        PreviewHost.IsVisible = false;
        Body.IsVisible = true;
        ToolbarGlass.IsVisible = true;
        BuildPill();
        // A note opened to read has no cursor yet. Writing goes on at its end.
        if (_openedToRead)
            StartWriting();
        else
            Body.Focus();
        _openedToRead = false;
    }

    /// <summary>The note as it reads. Task boxes can be ticked here; the formatting bar is hidden.</summary>
    private async Task ShowPreviewAsync()
    {
        await SaveAsync();
        var html = HtmlRenderer.Page(MarkdownRenderer.ToHtml(Body.Text ?? "", sayTime: BottomSheet.When), ViewMode.Reading,
            new ReaderSettings(_themes.Current, _settings.ReadingFontSize, TopInsetPx: Strip.Height, BottomInsetPx: Pill.Height, TaskBoxes: true));
        Preview.Source = new HtmlWebViewSource { Html = html, BaseUrl = "file:///android_asset/" };
        Body.PutAway();
        Body.IsVisible = false;
        ToolbarGlass.IsVisible = false;
        PreviewHost.IsVisible = true;
        BuildPill();
        _chromeSync?.Sync();
    }

    private WebView Preview => _preview ??= CreatePreview();

    /// <summary>The preview is made on first use, because a WebView is slow to create.</summary>
    private WebView CreatePreview()
    {
        var web = NoteWebView.Create(onTask: TickAsync);
        PreviewHost.Content = web;
        _chromeSync = new WebChrome(web, () => Strip, () => Dock);
        _chromeSync.Track(Strip, Dock, Pill);
        return web;
    }

    /// <summary>A box ticked in the view. The page already shows the tick, so only the note changes.</summary>
    private async Task TickAsync(int index)
    {
        var tasks = NoteTasks.Parse(Body.Text ?? "");
        if (index < 0 || index >= tasks.Count)
            return;
        Replace(NoteTasks.Toggle(Body.Text ?? "", tasks[index].Line));
        await SaveAsync();
    }

    /// <summary>Hands the note to Android's share sheet as a file.</summary>
    private async Task ShareAsync()
    {
        await SaveAsync();
        // The sheet rises from the bottom edge, so the keyboard goes away first.
        Body.PutAway();
        var title = _note.Title.Length > 0 ? _note.Title : T("Note");
        // Word comes first: it is what most people can open.
        await BottomSheet.MenuAsync(this, T("Share as"), null,
            new SheetOption(T("Word (.docx)"), () => Send(".docx", () => Core.Export.DocxWriter.FromMarkdown(_note.Body, title))),
            new SheetOption(T("Plain text (.txt)"), () => Send(".txt", () => Text(MarkdownRenderer.ToPlainText(_note.Body)))),
            new SheetOption(T("Markdown (.md)"), () => Send(".md", () => Text(_note.Body))),
            new SheetOption(T("Web page (.html)"), () => Send(".html", () => Text(HtmlRenderer.Page(MarkdownRenderer.ToHtml(_note.Body, sayTime: BottomSheet.Date), ViewMode.Reading, new ReaderSettings(ThemeCatalog.Get("Daylight")))))));

        static byte[] Text(string s) => System.Text.Encoding.UTF8.GetBytes(s);

        async Task Send(string extension, Func<byte[]> make)
        {
            var name = DocumentService.SafeFileName(title, "Note");
            await DocumentService.ShareAsync((name.Length > 60 ? name[..60].TrimEnd() : name) + extension, async copy => await copy.WriteAsync(make()));
        }
    }

    /// <summary>Back closes an open sheet before it leaves the page.</summary>
    protected override bool OnBackButtonPressed() => BottomSheet.Dismiss(this) || base.OnBackButtonPressed();
}
