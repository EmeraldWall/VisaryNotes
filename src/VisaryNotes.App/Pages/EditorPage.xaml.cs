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
    private WebView? _preview;

    public EditorPage(LibraryRepository repo, SettingsService settings, ThemeService themes)
    {
        _repo = repo;
        _settings = settings;
        _themes = themes;
        InitializeComponent();

        BuildToolbar();
        Body.TextChanged += (_, e) => OnTextChanged(e.NewTextValue ?? "");
        Commands.SetActions(new BarAction(Icons.Share, T("Share"), ShareAsync), new BarAction(Icons.Edit, T("Edit"), TogglePreviewAsync, IsPrimary: true));
        ShowTools();
    }

    private bool _openedToRead;

    /// <summary>What a new checklist starts with. Left as it is, there is nothing to save.</summary>
    private string? _template;

    /// <summary>A note begun empty: its first line becomes its heading when Enter is pressed after it.</summary>
    private bool _awaitsTitle;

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
            _awaitsTitle = true;

        // Notes brought in from a computer can hold Windows line ends, which Android's editor counts differently.
        _note.Body = _note.Body.ReplaceLineEndings("\n");
        _history = new EditHistory(_note.Body);
        Body.Text = _note.Body;
        _loaded = true;
        ShowHistory();
        ShowState(_note.Id == 0 ? "" : T("Saved"));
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

    /// <summary>Writing has Preview and Share at the top and the formatting below; reading has Edit as its main action.</summary>
    private void ShowTools()
    {
        var reading = PreviewHost.IsVisible;
        Top.Trailing = reading ? null : new HorizontalStackLayout
        {
            Children =
            {
                Pressable.Quiet(Icons.Make(Icons.Preview), T("Preview"), () => _ = TogglePreviewAsync()),
                Pressable.Quiet(Icons.Make(Icons.Share), T("Share"), () => _ = ShareAsync())
            }
        };
        Formatting.IsVisible = !reading;
        Commands.IsVisible = reading;
    }

    private void BuildToolbar()
    {
        Pressable Add(string label, string icon, Action apply)
        {
            var button = Pressable.Quiet(Icons.Make(icon), label, apply);
            Toolbar.Add(button);
            return button;
        }

        _undo = Add(T("Undo"), Icons.Undo, () => Step(_history.Undo()));
        _redo = Add(T("Redo"), Icons.Redo, () => Step(_history.Redo()));
        Add(T("Checklist"), Icons.Checklist, () => LinePrefix("- [ ] "));
        Add(T("Bold"), Icons.Bold, () => Wrap("**"));
        Add(T("Heading"), Icons.Heading, () => LinePrefix("## "));
        Add(T("Bulleted list"), Icons.Bullets, () => LinePrefix("- "));
        Add(T("Remind me"), Icons.Alarm, () => _ = RemindAsync());
        Add(T("Quote"), Icons.Quote, () => LinePrefix("> "));
        Add(T("Italic"), Icons.Italic, () => Wrap("*"));
        Add(T("Link"), Icons.Link, () => Wrap("[", "](https://)"));
        Add(T("Code"), Icons.Code, () => Wrap("`"));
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
        // The app's own additions wait for the change that is going on: Android does not allow another one inside it.
        if (_awaitsTitle && text.Contains('\n'))
        {
            _awaitsTitle = false;
            if (ListTyping.TitleLine(text) is { } title)
            {
                Dispatcher.Dispatch(() =>
                {
                    if (Body.Text == text)
                        Body.Change(title, Body.Selection.Start + title.Inserted.Length);
                });
                return;
            }
        }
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
        ShowState(T("Editing"), counted: false);
        _saveDelay?.Cancel();
        var token = (_saveDelay = new CancellationTokenSource()).Token;
        Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(800), async () =>
        {
            if (!token.IsCancellationRequested)
                await SaveAsync();
        });
    }

    /// <summary>Save state with a word count, as writing apps show, so progress is visible at a glance.</summary>
    private void ShowState(string state, bool counted = true)
    {
        Top.Title = _note.Id == 0 ? T("New note") : T("Note");
        var words = counted ? TextCount.Words(Body.Text ?? "") : 0;
        Top.Caption = words == 0 ? state : $"{state}, {N(words, "1 word", "{0} words")}";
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
                ShowState(T("Saved"));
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
                ShowState(T("Not saved"), counted: false);
                _ = Notice.ShowAsync(this, T("The note could not be saved. Check that the phone has free space."), T("Try again"), SaveAsync, Dock);
                return;
            }
            if (Body.Text == body)
                ShowState(T("Saved"));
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
        ShowTools();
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
            new ReaderSettings(_themes.Current, _settings.ReadingFontSize, TaskBoxes: true));
        Preview.Source = new HtmlWebViewSource { Html = html, BaseUrl = "file:///android_asset/" };
        Body.PutAway();
        Body.IsVisible = false;
        PreviewHost.IsVisible = true;
        ShowTools();
    }

    private WebView Preview => _preview ??= CreatePreview();

    /// <summary>The preview is made on first use, because a WebView is slow to create.</summary>
    private WebView CreatePreview()
    {
        var web = NoteWebView.Create(onTask: TickAsync);
        PreviewHost.Content = web;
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
            new SheetOption(Icons.Licence, T("Word (.docx)"), () => Send(".docx", () => Core.Export.DocxWriter.FromMarkdown(_note.Body, title, BottomSheet.Date))),
            new SheetOption(Icons.Notes, T("Plain text (.txt)"), () => Send(".txt", () => Text(MarkdownRenderer.ToPlainText(_note.Body)))),
            new SheetOption(Icons.Notes, T("Markdown (.md)"), () => Send(".md", () => Text(_note.Body))),
            new SheetOption(Icons.Code, T("Web page (.html)"), () => Send(".html", () => Text(HtmlRenderer.Page(MarkdownRenderer.ToHtml(_note.Body, sayTime: BottomSheet.Date), ViewMode.Reading, new ReaderSettings(ThemeCatalog.Get("Daylight")))))),
            new SheetOption(Icons.Print, T("Print or save as PDF"), () =>
            {
#if ANDROID
                Platforms.Android.Printing.Html(HtmlRenderer.NoteForPrint(_note.Body, ThemeCatalog.Get("Daylight"), BottomSheet.Date), title, sideways: false);
#endif
                return Task.CompletedTask;
            }));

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
