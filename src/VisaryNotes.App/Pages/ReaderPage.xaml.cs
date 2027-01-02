using System.Text.Json;
using VisaryNotes.App.Controls;
using VisaryNotes.App.Services;
using VisaryNotes.Core.Data;
using VisaryNotes.Core.Documents;
using VisaryNotes.Core.Rendering;
using VisaryNotes.Core.Theming;
using static VisaryNotes.Core.Localization.L;

namespace VisaryNotes.App.Pages;

/// <summary>
/// Shows a document in its two views, with highlights, find and Quote to note.
/// Routes: reader?doc=, with hl= to open at a highlight, find= to open at a match, and back=app when another app sent
/// the file, so the system's Back returns to that app.
/// </summary>
public partial class ReaderPage : ContentPage, IQueryAttributable
{
    /// <summary>Pages the page itself keeps beyond the ones it asked for (KEEP in reader.js).</summary>
    private const int Kept = 4;

    private readonly LibraryRepository _repo;
    private readonly DocumentService _docs;
    private readonly SettingsService _settings;
    private readonly ThemeService _themes;
    private readonly WebChrome _chromeSync;
    private OpenedDocument? _opened;
    private bool _closed;
    private IReadOnlyList<HighlightMark> _marks = [];
    private ViewMode _mode = ViewMode.Reading;
    private double _progress;
    private int _page;
    private bool _chrome = true;
    private bool _pageReady;
    private bool _backToApp;
    private int _goToMark;
    private string? _goToMatch;

    public ReaderPage(LibraryRepository repo, DocumentService docs, SettingsService settings, ThemeService themes)
    {
        _repo = repo;
        _docs = docs;
        _settings = settings;
        _themes = themes;
        InitializeComponent();

        _chromeSync = new WebChrome(Web, () => Top, () => Dock);
        _chromeSync.Track(Top, Dock, Tools);

        Modes.SelectedChanged += async (_, i) =>
        {
            _mode = (ViewMode)i;
            await RenderAsync();
        };
        Web.Navigating += OnWebNavigating;
        Web.SelectionActions = [new SelectionAction("quote", T("Quote to note")), new SelectionAction("highlight", T("Highlight"))];
        Web.SelectionActionChosen += async (_, chosen) => await OnSelectionActionAsync(chosen.Id, chosen.Passage);
        Web.Navigated += async (_, _) => await OnPageReadyAsync();
        CloseSheet.Content = Icons.Make(Icons.Close);
        CloseSheet.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(() => ShowSheet(false)) });
        SendThought.Content = Icons.Make(Icons.Send, "AccentText");
        SendThought.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(async () => await AddThoughtAsync()) });
        OpenNote.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(async () => await OpenLinkedNoteAsync()) });
        FindPrev.Content = Icons.Make(Icons.Up);
        FindNext.Content = Icons.Make(Icons.Down);
        FindClose.Content = Icons.Make(Icons.Close);
        FindPrev.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(() => FindStep(-1)) });
        FindNext.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(() => FindStep(1)) });
        FindClose.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(() => SetFinding(false)) });
        FindEntry.TextChanged += async (_, e) => await FindAsync(e.NewTextValue ?? "");
        FindEntry.Completed += (_, _) => FindStep(1);
        Thought.Completed += async (_, _) => await AddThoughtAsync();
        Top.Leaving = LeaveWork;
        SizeChanged += (_, _) => Sheet.HeightRequest = Height * 0.55;
    }

    // Opening and closing

    public async void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        string? Value(string key) => query.TryGetValue(key, out var v) ? Uri.UnescapeDataString(v?.ToString() ?? "") : null;
        // Shell applies the same query again when the user comes back from another page.
        if (_opened is not null || !int.TryParse(Value("doc"), out var id))
            return;
        int.TryParse(Value("hl"), out _goToMark);
        _goToMatch = Value("find");
        _backToApp = Value("back") == "app";

        OpenedDocument? opened;
        try
        {
            Top.Title = (await _repo.GetDocumentAsync(id))?.DisplayName ?? "";
            opened = await OpenAsync(id);
            if (opened is null)
                return;
            _marks = await _repo.GetHighlightsAsync(opened.Entry.Id);
        }
        catch (Exception ex)
        {
            await LeaveAsync(T("This file could not be opened"), DocumentService.Reason(ex));
            return;
        }
        if (_closed)
        {
            // The user went back before the file was open.
            opened.Document.Dispose();
            return;
        }

        _opened = opened;
        var (entry, doc) = (opened.Entry, opened.Document);
        _progress = entry.Progress;
        var pagesOnly = !doc.HasText;
        var textOnly = !doc.HasOriginal || doc.Pdf is not null && opened.Password is not null && !CanDrawLocked;
        _mode = pagesOnly ? ViewMode.Original : textOnly ? ViewMode.Reading : (ViewMode)entry.ViewMode;
        Modes.SetItems(doc.IsSheet ? [T("Cards"), T("Table")] : doc.IsSlides ? [T("Text"), T("Slides")] : [T("Reading"), T("Original")], (int)_mode);
        Modes.IsVisible = !pagesOnly && !textOnly;
        ShowTrailing();
        Top.Title = entry.DisplayName;
        _docs.Changed += OnNamesChanged;
        WebRestart.Restarted += OnWebRestarted;
        WebRestart.GaveUp += OnWebGaveUp;
        PublishToWidget();
        BuildTools();
        await RenderAsync();
        if (pagesOnly)
            _ = Notice.ShowAsync(this, PdfReader.ScanWarning, above: Dock);
        else
            ShowQuoteTipOnce();
    }

    /// <summary>Opens the document, asking for its password until the right one is given. Null when the user gave up.</summary>
    private async Task<OpenedDocument?> OpenAsync(int id)
    {
        string? password = null;
        while (true)
        {
            try
            {
                var opening = _docs.OpenAsync(id, password);
                _ = SayOpeningAsync(opening);
                if (await opening is { } opened)
                    return opened;
                await LeaveAsync(T("Document not found"), T("The file is no longer on this phone. Your notes and quotes from it are kept."));
                return null;
            }
            catch (PasswordNeededException)
            {
                password = await BottomSheet.PromptAsync(this, T("This file needs a password"), "", T("Open"), T("Password"),
                    password is null
                        ? T("The sender usually tells you what it is, such as a date of birth or an account number. VisaryNotes does not store it.")
                        : T("That password did not work. Check capital letters and spaces, then try again."),
                    password: true);
                if (password is null)
                {
                    await Go.BackAsync(this);
                    return null;
                }
            }
        }
    }

    /// <summary>Most files open at once. A long one says that it is on its way.</summary>
    private async Task SayOpeningAsync(Task opening)
    {
        if (await Task.WhenAny(opening, Task.Delay(700)) != opening)
            await Notice.ShowAsync(this, T("Opening the file"), above: Dock, until: opening);
    }

    private async Task LeaveAsync(string title, string message)
    {
        if (_closed)
            return;
        await BottomSheet.AlertAsync(this, title, message);
        await Go.BackAsync(this);
    }

    private async void OnNamesChanged()
    {
        if (_opened is not { } opened || await _repo.GetDocumentAsync(opened.Entry.Id) is not { } now)
            return;
        opened.Entry.DisplayName = now.DisplayName;
        Top.Title = now.DisplayName;
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        PublishToWidget();
        // Another page may only be covering this one.
        Dispatcher.Dispatch(() =>
        {
            if (Shell.Current?.Navigation.NavigationStack.Contains(this) != true)
                Close();
        });
    }

    /// <summary>Gives back what an open file holds: a PDF keeps all of itself in memory.</summary>
    private void Close()
    {
        _closed = true;
        KeepWork();
        _render++;
        _findCancel?.Cancel();
        _docs.Changed -= OnNamesChanged;
        WebRestart.Restarted -= OnWebRestarted;
        WebRestart.GaveUp -= OnWebGaveUp;
        ClosePages();
        _opened?.Document.Dispose();
        _opened = null;
    }

    /// <summary>The two views where the file has them, then its notes, then the rest. On the left for a left hand.</summary>
    private void BuildTools()
    {
        var notes = CommandBar.Button(Icons.Notes, _marks.Count > 0 ? T("Notes ({0})", _marks.Count) : T("Notes"), ShowLinkedNoteAsync);
        var more = CommandBar.Button(Icons.More, T("More"), MoreAsync);
        View[] order = !Modes.IsVisible ? [notes, more] : _settings.Hand == Handedness.Left ? [more, notes, Modes] : [Modes, notes, more];
        ToolRow.Clear();
        ToolRow.ColumnDefinitions.Clear();
        foreach (var view in order)
        {
            ToolRow.ColumnDefinitions.Add(new ColumnDefinition(view == Modes || !Modes.IsVisible ? GridLength.Star : GridLength.Auto));
            ToolRow.Add(view, ToolRow.ColumnDefinitions.Count - 1);
        }
        Tools.IsVisible = !FindBar.IsVisible;
    }

    // The page

    private async Task RenderAsync()
    {
        if (_opened is null)
            return;
        var render = ++_render;
        // The page reserves the bars' space from the first frame (sizes from the design tokens); the
        // WebChrome sync refines it. Text also follows Android's system font size.
        var settings = new ReaderSettings(_themes.Current, _settings.ReadingFontSize * SystemFontScale(),
            TopInsetPx: ThemeCatalog.Token("size", "h-strip"), BottomInsetPx: ThemeCatalog.Token("size", "h-bar"));
        var (doc, mode, marks) = (_opened.Document, _mode, _marks);
        string html;
        try
        {
            html = await Task.Run(() => doc.Html(mode, settings, marks));
        }
        catch (Exception) when (render != _render)
        {
            // The reader left, or chose the other view, while this one was being made.
            return;
        }
        if (render != _render)
            return;
        _pageReady = false;
        _sent.Clear();
        _wanted = (0, -1);
        Web.Source = new HtmlWebViewSource { Html = html, BaseUrl = "file:///android_asset/" };
        ShowProgress();
    }

    /// <summary>Android ended the process that draws the page. The page is loaded again at the place it was.</summary>
    private async void OnWebRestarted(WebView web)
    {
        if (web == Web)
            await RenderAsync();
    }

    private async void OnWebGaveUp(WebView web)
    {
        if (web == Web)
            await LeaveAsync(T("This file could not be opened"), T("This file is too large to open on a phone."));
    }

    private void ShowProgress() =>
        Top.Caption = _opened is { Document.IsPaged: true } o ? $"{Math.Max(1, _page > 0 ? _page : (int)(_progress * o.Document.PageCount) + 1).ToString(Culture)} / {o.Document.PageCount}" : $"{Math.Round(_progress * 100)}%";

    /// <summary>
    /// Runs once per page load. Both the WebView's Navigated event and the page's own "ready" message call it,
    /// because either can be missed.
    /// </summary>
    private async Task OnPageReadyAsync()
    {
        if (_pageReady || _opened is null)
            return;
        _pageReady = true;
        _chromeSync.Sync();
        await Web.CallAsync("vnScrollTo", _progress);
        await TellPageAsync();
        if (_goToMark > 0)
        {
            await Web.CallAsync("vnGoMark", _goToMark);
            _goToMark = 0;
        }
        if (_goToMatch is { Length: > 0 } match)
        {
            _goToMatch = null;
            SetFinding(true, focus: false);
            _fromSearch = true;
            FindEntry.Text = match;
        }
    }

    private async void OnWebNavigating(object? sender, WebNavigatingEventArgs e)
    {
        if (NoteWebView.IsOwnPage(e.Url))
            return;
        e.Cancel = true;
        if (Web.Receive(e.Url) is not { } messages)
        {
            // Links in documents open in the browser, never inside the reader.
            await NoteWebView.OpenOutsideAsync(e.Url);
            return;
        }
        foreach (var m in messages)
        {
            if (_opened is null)
                return;
            switch (m.Kind)
            {
                case "ready":
                    await OnPageReadyAsync();
                    break;
                case "tap" when _work is null:
                    SetChrome(!_chrome);
                    break;
                case "edit":
                    await EditParagraphAsync(m.Int("p"));
                    break;
                case "cell":
                    await EditCellAsync(m.Int("s"), m.Int("r"), m.Int("c"));
                    break;
                case "stamped":
                    await OnStampedAsync();
                    break;
                case "mark":
                    await MarkActionsAsync(m.Int("i"));
                    break;
                case "pages":
                    _wanted = (Math.Max(1, m.Int("from")), Math.Min(_opened.Document.PageCount, m.Int("to")));
                    await FeedPagesAsync();
                    break;
                case "rows":
                    await SendRowsAsync(m.Int("s"), m.Int("from"), m.Int("to"));
                    break;
                case "row":
                    await RowAsync(m.Int("s"), m.Int("r"));
                    break;
                case "progress":
                    _progress = Math.Clamp(m.Number("f"), 0, 1);
                    _page = m.Int("page");
                    ShowProgress();
                    await _repo.SetProgressAsync(_opened.Entry.Id, _progress, (int)_mode);
                    break;
            }
        }
    }

    // Pages and rows, sent as the reader comes near them

    private readonly HashSet<int> _sent = [];
    private (int From, int To) _wanted = (0, -1);
    private bool _feeding;
    /// <summary>Counts page loads, so work for a page that is gone stops.</summary>
    private int _render;

    private async Task FeedPagesAsync()
    {
        // The page lets go of drawn pages that are far away, so they are sent again when the reader returns.
        if (_mode == ViewMode.Original)
            _sent.RemoveWhere(n => n < _wanted.From - Kept || n > _wanted.To + Kept);
        if (_feeding)
            return;
        _feeding = true;
        try
        {
            while (_opened is { } opened && Next() is { } n)
            {
                var (render, mode, doc) = (_render, _mode, opened.Document);
                _sent.Add(n);
                if (doc.Pdf is { } pdf && mode == ViewMode.Original)
                {
                    var words = Task.Run(() => HtmlRenderer.WordsJson(pdf.Words(n)));
                    var image = await DrawPageAsync(n);
                    if (render != _render)
                        continue;
                    if (image is not null)
                        await Web.CallAsync("vnPageImage", n, image);
                    var json = await words;
                    if (render == _render)
                        await Web.CallAsync("vnPageText", n, new PageMessages.Json(json));
                }
                else
                {
                    var html = await Task.Run(() => doc.PageHtml(n, mode));
                    if (render == _render)
                        await Web.CallAsync("vnPageFlow", n, html);
                }
            }
        }
        catch (Exception ex) when (ex is ObjectDisposedException or OperationCanceledException)
        {
            // The reader left while a page was being prepared.
        }
        finally
        {
            _feeding = false;
        }

        // The page in front of the reader first, then the ones around it.
        int? Next()
        {
            // The page asks for one more on each side. The one in sight comes first, then those after it, then the one before.
            var first = _wanted.From == 1 ? 1 : _wanted.From + 1;
            return Enumerable.Range(_wanted.From, Math.Max(0, _wanted.To - _wanted.From + 1)).Where(n => !_sent.Contains(n)).OrderBy(n => n < first).ThenBy(n => n).Cast<int?>().FirstOrDefault();
        }
    }

#if ANDROID
    private Platforms.Android.PdfPages? _pages;
    private bool _drawFailed;
    private static bool CanDrawLocked => Platforms.Android.PdfPages.CanDrawLocked;

    /// <summary>A PDF page as Android draws it, or null when it cannot. The page's text can still be read then.</summary>
    private async Task<string?> DrawPageAsync(int n)
    {
        if (_drawFailed || _opened is not { } opened)
            return null;
        try
        {
            var pages = _pages ??= await Task.Run(() => new Platforms.Android.PdfPages(opened.Entry.Uri, opened.Password));
            if (_closed)
            {
                ClosePages();
                return null;
            }
            var url = await pages.DrawAsync(n, CancellationToken.None);
            if (url is not null || _closed)
                return url;
        }
        catch (Exception ex) when (ex is Java.Lang.Throwable or IOException)
        {
            _drawFailed = true;
        }
        _ = Notice.ShowAsync(this, T("Page {0} could not be drawn. Reading view may still show its text.", n), above: Dock);
        return null;
    }

    private void ClosePages()
    {
        _pages?.Dispose();
        _pages = null;
    }
#else
    private static bool CanDrawLocked => false;
    private static Task<string?> DrawPageAsync(int n) => Task.FromResult<string?>(null);
    private static void ClosePages() { }
#endif

    private async Task SendRowsAsync(int sheet, int from, int to)
    {
        if (_opened?.Document.Model?.Sheets.ElementAtOrDefault(sheet - 1) is not { } s)
            return;
        var (render, mode) = (_render, _mode);
        var html = await Task.Run(() => SheetRenderer.Rows(s, from, to, mode));
        if (render == _render)
            await Web.CallAsync("vnRows", sheet, from, to, html);
    }

    /// <summary>A row of a table by itself, because a wide row cannot be read across on a phone.</summary>
    private async Task RowAsync(int sheet, int row)
    {
        if (_opened?.Document.Model?.Sheets.ElementAtOrDefault(sheet - 1) is not { } s || s.Fields(row) is not { Count: > 0 } fields)
            return;
        var list = new VerticalStackLayout { Spacing = ThemeCatalog.Token("space", "sp-3") };
        foreach (var (name, value) in fields)
            list.Add(new VerticalStackLayout
            {
                Children =
                {
                    new Label { Text = name, Style = (Style)Application.Current!.Resources["Second"] },
                    new Label { Text = value, Style = (Style)Application.Current.Resources["Body"], MaxLines = int.MaxValue, LineBreakMode = LineBreakMode.WordWrap }
                }
            });
        if (await BottomSheet.DetailsAsync(this, T("Row {0}", s.Rows[row].Number), list, T("Copy")))
        {
            await Clipboard.Default.SetTextAsync(string.Join('\n', fields.Select(f => $"{f.Name}: {f.Value}")));
            _ = Notice.ShowAsync(this, T("Copied"), above: Dock);
        }
    }

    // Highlights and quotes

    /// <summary>Quote to note and Highlight, chosen in the system's selection toolbar.</summary>
    private async Task OnSelectionActionAsync(string action, Passage passage)
    {
        if (_opened is null)
            return;
        if (action == "quote")
            await QuoteAsync(passage);
        else
            await _repo.AddHighlightAsync(_opened.Entry.Id, passage);
        await RefreshMarksAsync();
    }

    private async Task QuoteAsync(Passage passage)
    {
        await _repo.QuoteToNoteAsync(_opened!.Entry.Id, _opened.Entry.DisplayName, passage);
        // Confirm without covering the page, so reading continues; the note is one tap away.
        _ = Notice.ShowAsync(this, T("Quoted into your note"), T("View"), ShowLinkedNoteAsync, Dock);
    }

    private async Task RefreshMarksAsync()
    {
        if (_opened is null)
            return;
        _marks = await _repo.GetHighlightsAsync(_opened.Entry.Id);
        BuildTools();
        await Web.CallAsync("vnSetHighlights", new PageMessages.Json(HtmlRenderer.MarksJson(_marks)));
    }

    /// <summary>A tap on a highlight. Taking one off can be undone.</summary>
    private async Task MarkActionsAsync(int id)
    {
        if (_marks.FirstOrDefault(m => m.Id == id) is not { } mark)
            return;
        await BottomSheet.MenuAsync(this, T("Highlight"), mark.Text.Length > 160 ? mark.Text[..160].TrimEnd() + "\u2026" : mark.Text,
            new SheetOption(Icons.Quote, T("Quote to note"), async () =>
            {
                await QuoteAsync(new Passage(mark.Text, mark.Before, mark.After, mark.Page));
                await RefreshMarksAsync();
            }),
            new SheetOption(Icons.Copy, T("Copy"), async () =>
            {
                await Clipboard.Default.SetTextAsync(mark.Text);
                _ = Notice.ShowAsync(this, T("Copied"), above: Dock);
            }),
            new SheetOption(Icons.Delete, T("Remove highlight"), async () =>
            {
                if (await _repo.RemoveHighlightAsync(id) is not { } removed)
                    return;
                await RefreshMarksAsync();
                _ = Notice.ShowAsync(this, T("Highlight removed"), T("Undo"), async () =>
                {
                    await _repo.RestoreHighlightAsync(removed);
                    await RefreshMarksAsync();
                }, Dock);
            }));
    }

    /// <summary>Keeps the Continue Reading widget current.</summary>
    private void PublishToWidget()
    {
#if ANDROID
        if (_opened is not null)
            Platforms.Android.Widgets.WidgetActions.PublishReading(_opened.Entry.DisplayName, _progress);
#endif
    }

    /// <summary>
    /// The read, quote and write loop is the app's core but selection is invisible
    /// until tried, so the first document opened shows how, once.
    /// </summary>
    private void ShowQuoteTipOnce()
    {
        if (Preferences.Default.Get("tip_quote_seen", false) || _opened?.Document.IsSheet == true)
            return;
        Preferences.Default.Set("tip_quote_seen", true);
        _ = Notice.ShowAsync(this, T("Tip: press and hold a word, then drag to select. Highlight it or quote it into a note."), above: Dock);
    }

    /// <summary>A tap on the page hides all chrome for immersive reading, a second tap shows it.</summary>
    private void SetChrome(bool on)
    {
        _chrome = on;
        _chromeSync.Immersive = !on;
        Top.IsVisible = on;
        Dock.IsVisible = on;
    }

    // Notes

    private WebView? _noteView;

    /// <summary>The linked note view is made when the sheet first opens, because a WebView is slow to create.</summary>
    private WebView NoteView
    {
        get
        {
            if (_noteView is null)
            {
                _noteView = NoteWebView.Create(onDocument: async (document, highlight) =>
                {
                    if (document != _opened?.Entry.Id)
                    {
                        await Go.ToAsync($"reader?doc={document}&hl={highlight}");
                        return;
                    }
                    ShowSheet(false);
                    if (highlight > 0)
                        await Web.CallAsync("vnGoMark", highlight);
                });
                NoteHost.Content = _noteView;
            }
            return _noteView;
        }
    }

    private async Task ShowLinkedNoteAsync()
    {
        if (_opened is null)
            return;
        var note = await _repo.GetLinkedNoteAsync(_opened.Entry.Id);
        SheetTitle.Text = note?.Title ?? T("No notes yet");
        var body = note is not null ? MarkdownRenderer.WithoutTitle(note.Body) : T("Select text in the document and choose **Quote to note**. The quote lands here with a link back to its place.");
        var html = HtmlRenderer.Page(MarkdownRenderer.ToHtml(body, sayTime: BottomSheet.When), ViewMode.Reading, new ReaderSettings(_themes.Current, 16));
        NoteView.Source = new HtmlWebViewSource { Html = html, BaseUrl = "file:///android_asset/" };
        OpenNote.IsVisible = note is not null;
        ShowSheet(true);
    }

    private void ShowSheet(bool on)
    {
        Sheet.IsVisible = on;
        Dock.IsVisible = !on && _chrome;
    }

    private async Task AddThoughtAsync()
    {
        if (_opened is null || string.IsNullOrWhiteSpace(Thought.Text))
            return;
        var note = await _repo.GetOrCreateLinkedNoteAsync(_opened.Entry.Id, _opened.Entry.DisplayName);
        note.Body = note.Body.TrimEnd('\n') + "\n\n" + Thought.Text.Trim() + "\n";
        await _repo.SaveNoteAsync(note);
        Thought.Text = "";
        await ShowLinkedNoteAsync();
    }

    private async Task OpenLinkedNoteAsync()
    {
        if (_opened is not null && await _repo.GetLinkedNoteAsync(_opened.Entry.Id) is { } note)
            await Go.ToAsync($"editor?note={note.Id}");
    }

    private static double SystemFontScale()
    {
#if ANDROID
        var scale = Platform.CurrentActivity?.Resources?.Configuration?.FontScale ?? 1f;
        return Math.Clamp(scale, 0.85, 2.0);
#else
        return 1;
#endif
    }

    // Reading tools

    /// <summary>Reading tools that similar readers offer, kept in one sheet so the bar stays short.</summary>
    private Task MoreAsync()
    {
        if (_opened is null)
            return Task.CompletedTask;
        var doc = _opened.Document;
        return BottomSheet.MenuAsync(this, _opened.Entry.DisplayName, null,
            new SheetOption(Icons.Contents, T("Contents"), ContentsAsync),
            doc.IsPaged && doc.PageCount > 3 ? new SheetOption(Icons.GoToPage, T("Go to page"), GoToPageAsync) : null,
            _mode == ViewMode.Reading ? new SheetOption(Icons.TextSize, T("Text size"), TextSizeAsync) : null,
            doc.Pdf is not null && _opened.Password is null ? new SheetOption(Icons.Pages, T("Arrange pages"), () => Go.ToAsync($"pages?docs={_opened!.Entry.Id}")) : null,
            CanPrint ? new SheetOption(Icons.Print, T("Print or save as PDF"), PrintAsync) : null,
            new SheetOption(Icons.Share, T("Share file"), ShareAsync));
    }

    private async Task GoToPageAsync()
    {
        var count = _opened!.Document.PageCount;
        var typed = await BottomSheet.PromptAsync(this, T("Go to page"), "", T("Go"), T("1 to {0}", count), keyboard: Keyboard.Numeric);
        if (int.TryParse(typed, out var n))
            await Web.CallAsync("vnGoPage", Math.Clamp(n, 1, count), 0);
    }

    /// <summary>The file's own table of contents, its slides or sheets, or the headings on the page.</summary>
    private async Task ContentsAsync()
    {
        if (_opened is null)
            return;
        var doc = _opened.Document;
        var items = new List<(int Level, string Title, int Page)>();
        if (doc.Pdf is { } pdf)
            items.AddRange(await Task.Run(pdf.Outline));
        else if (doc.IsSlides)
            items.AddRange(doc.Model!.Slides.Select(s => (1, $"{s.Number}. {(s.Title.Length > 0 ? s.Title : T("Slide {0}", s.Number))}", s.Number)));
        else if (doc.IsSheet)
            items.AddRange(doc.Model!.Sheets.Select((s, i) => (1, s.Name, i + 1)));
        else if (await Web.CallAsync("vnHeadings") is { } raw)
            items.AddRange((JsonSerializer.Deserialize<JsonElement[][]>(raw) ?? []).Select(h => (h[0].GetInt32(), h[1].GetString() ?? "", 0)));
        if (items.Count == 0)
        {
            await BottomSheet.AlertAsync(this, T("No contents"), T("This document has no list of contents or headings. Find in document can help instead."));
            return;
        }
        var top = items.Min(i => i.Level);
        var chosen = await BottomSheet.PickAsync(this, T("Contents"), items.Select(i => (i.Title, Math.Min(i.Level - top + 1, 4))));
        if (chosen < 0)
            return;
        if (items[chosen].Page > 0)
            await Web.CallAsync("vnGoPage", items[chosen].Page, 0);
        else
            await Web.CallAsync("vnGoHeading", chosen);
    }

    /// <summary>The text grows and shrinks behind the sheet while the finger moves, and the line being read stays in place.</summary>
    private async Task TextSizeAsync()
    {
        var size = new TextSizeSlider(_settings);
        var (wanted, busy) = (0.0, false);
        size.Changed += async s =>
        {
            // A long document needs a moment for each size. Only the newest one is worth showing.
            wanted = s;
            if (busy)
                return;
            busy = true;
            for (var shown = 0.0; shown != wanted && !_closed;)
                await Web.CallAsync("vnTextSize", (shown = wanted) * SystemFontScale());
            busy = false;
        };
        if (await BottomSheet.AdjustAsync(this, T("Text size"), T("Your phone's own text size is also applied."), size, T("Reset")))
            size.Reset();
    }

    private Task ShareAsync() =>
        _opened is null ? Task.CompletedTask : DocumentService.ShareAsync(_opened.Entry);

    // Find

    private CancellationTokenSource? _findCancel;
    private List<(int Page, int At, int Row)> _hits = [];
    private int _hit;
    private int _found;
    private bool _fromSearch;

    private void SetFinding(bool on, bool focus = true)
    {
        // A hidden field can no longer ask for the keyboard to be put away.
        if (!on)
            FindEntry.PutAway();
        FindBar.IsVisible = on;
        Tools.IsVisible = !on && _opened is not null;
        if (on)
        {
            if (focus)
                FindEntry.Focus();
            return;
        }
        FindEntry.Text = "";
    }

    /// <summary>
    /// The page paints the matches it holds. For a file that is sent page by page, the matches of the whole file are
    /// counted here at the same time, starting from where the reader is.
    /// </summary>
    private async Task FindAsync(string text)
    {
        _findCancel?.Cancel();
        var cancel = _findCancel = new CancellationTokenSource();
        _hits = [];
        _hit = _found = 0;
        FindCount.Text = "";
        if (_opened is not { } opened)
            return;
        if (string.IsNullOrWhiteSpace(text))
        {
            await Web.CallAsync("vnFind", "", 0, 0);
            return;
        }
        var fromSearch = _fromSearch;
        _fromSearch = false;
        try
        {
            await Task.Delay(250, cancel.Token);
            if (!opened.Document.IsPaged && !opened.Document.IsSheet)
            {
                _found = int.TryParse(await Web.CallAsync("vnFind", text, 0, 0), out var n) ? n : 0;
                ShowFound(done: true);
                TryWord();
                return;
            }
            var here = Math.Max(1, _page);
            var hits = _hits;
            var started = false;
            await Task.Run(async () =>
            {
                var shown = Environment.TickCount64;
                foreach (var hit in opened.Document.Find(text, cancel.Token))
                {
                    lock (hits)
                        hits.Add(hit);
                    if (!started && hit.Page >= here)
                    {
                        started = true;
                        await MainThread.InvokeOnMainThreadAsync(() => GoToHitAsync(hits.Count - 1));
                    }
                    else if (Environment.TickCount64 - shown > 300)
                    {
                        shown = Environment.TickCount64;
                        await MainThread.InvokeOnMainThreadAsync(() => ShowFound(done: false));
                    }
                }
            }, cancel.Token);
            if (!started && hits.Count > 0)
                await GoToHitAsync(0);
            ShowFound(done: true);
            TryWord();
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
            // Another letter was typed, or the reader left.
        }

        // The Library finds files that hold all the words, in any place. When they do not stand together, the longest is shown.
        void TryWord()
        {
            var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (fromSearch && _found == 0 && _hits.Count == 0 && words.Length > 1)
                FindEntry.Text = words.MaxBy(w => w.Length);
        }
    }

    private void ShowFound(bool done)
    {
        var total = Math.Max(_found, _hits.Count);
        FindCount.Text = total > 0 ? T("{0} of {1}", _hit + 1, total) : done ? T("None") : "";
        SemanticProperties.SetDescription(FindCount, total > 0 ? T("Match {0} of {1}", _hit + 1, total) : FindCount.Text);
    }

    private async Task GoToHitAsync(int index)
    {
        (int Page, int At, int Row) hit;
        lock (_hits)
        {
            if (index >= _hits.Count)
                return;
            hit = _hits[index];
        }
        _hit = index;
        ShowFound(done: false);
        await Web.CallAsync("vnFind", FindEntry.Text ?? "", hit.Page, _opened?.Document.IsSheet == true ? hit.Row : hit.At);
    }

    private async void FindStep(int by)
    {
        var total = Math.Max(_found, _hits.Count);
        if (total == 0)
            return;
        var next = (_hit + by + total) % total;
        if (_hits.Count > 0)
        {
            await GoToHitAsync(next);
            return;
        }
        _hit = next;
        ShowFound(done: true);
        await Web.CallAsync("vnFind", FindEntry.Text ?? "", 0, next);
    }

    /// <summary>Back closes what is open first: a sheet, find, the linked note. Then it leaves the page.</summary>
    protected override bool OnBackButtonPressed()
    {
        if (BottomSheet.Dismiss(this))
            return true;
        if (FindBar.IsVisible)
        {
            SetFinding(false);
            return true;
        }
        if (Sheet.IsVisible)
        {
            ShowSheet(false);
            return true;
        }
        if (LeaveWork())
            return true;
#if ANDROID
        if (_backToApp)
        {
            // The chat the file came from is right behind this app. The Library waits for the next visit.
            Platform.CurrentActivity?.MoveTaskToBack(true);
            _ = Shell.Current.Navigation.PopToRootAsync(false);
            return true;
        }
#endif
        return base.OnBackButtonPressed();
    }
}
