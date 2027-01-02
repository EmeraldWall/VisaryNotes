using VisaryNotes.App.Controls;
using VisaryNotes.App.Services;
using VisaryNotes.Core.Documents;
using VisaryNotes.Core.Rendering;
using VisaryNotes.Core.Theming;
using static VisaryNotes.Core.Localization.L;

namespace VisaryNotes.App.Pages;

/// <summary>
/// Changing the open document: the text of a Word or PowerPoint file, the cells of an Excel file, and signing or writing on a PDF.
/// Nothing is written until Save, and then into a copy, so the file that was received stays as it came.
/// </summary>
public partial class ReaderPage
{
    /// <summary>What has been changed so far. Every step is kept, so each can be undone.</summary>
    private sealed class Work
    {
        public required byte[] Original { get; init; }
        public required byte[] Now { get; set; }
        public List<TextEdit> Texts { get; } = [];
        public List<CellEdit> Cells { get; } = [];
        /// <summary>The marks on a PDF after every step, as the page tells them. The first is an empty page.</summary>
        public List<string> Marks { get; } = ["[]"];
        /// <summary>Cells whose new result only Excel can work out.</summary>
        public int Unknown { get; set; }
        public bool Changed => Texts.Count > 0 || Cells.Count > 0 || Marks.Count > 1;
    }

    private Work? _work;
    private bool _drawing;
    private bool _applying;

    private static string SignaturePath => Path.Combine(FileSystem.AppDataDirectory, "signature.json");

    private bool IsPdf => _opened?.Document.Pdf is not null;

    /// <summary>A copy of a protected file would have no password any more, so those are left alone.</summary>
    private bool CanChange => _opened is { Password: null, Document.Kind: DocumentKind.Docx or DocumentKind.Pptx or DocumentKind.Xlsx or DocumentKind.Pdf };

    private string ChangeLabel => IsPdf ? T("Sign or write on the page") : _opened!.Document.IsSheet ? T("Change cells") : T("Change the text");

    private async Task StartChangingAsync()
    {
        if (_opened is not { } opened || _work is not null)
            return;
        byte[] bytes;
        try
        {
            bytes = await File.ReadAllBytesAsync(opened.Entry.Uri);
            await Task.Run(() =>
            {
                // Says at once when the file does not allow it, not after the work is done.
                if (IsPdf)
                    PdfOrganizer.PagesOf(bytes);
                else if (!opened.Document.IsSheet)
                    TextEditor.Apply(opened.Document.Kind, bytes, []);
            });
        }
        catch (Exception ex)
        {
            await BottomSheet.AlertAsync(this, T("This file cannot be changed"), DocumentService.Reason(ex));
            return;
        }
        SetFinding(false);
        _work = new Work { Original = bytes, Now = bytes };
        if (opened.Document.IsSheet)
            opened.Document.Model!.Sheets.ForEach(s => s.OpenForTyping());
        ShowWork();
        // Cells are changed in the table and marks go on the drawn page. Words can be changed in either view.
        if (opened.Document.IsSheet || IsPdf && _mode != ViewMode.Original)
        {
            _mode = ViewMode.Original;
            Modes.Selected = (int)_mode;
            await RenderAsync();
        }
        else
        {
            await TellPageAsync();
        }
    }

    /// <summary>The page is told again after every load.</summary>
    private async Task TellPageAsync()
    {
        if (_work is not { } work)
            return;
        if (!IsPdf)
        {
            await Web.CallAsync("vnEditing", true);
            return;
        }
        await Web.CallAsync("vnMarking", true);
        await Web.CallAsync("vnSetStamps", new PageMessages.Json(work.Marks[^1]));
        await Web.CallAsync("vnDraw", _drawing);
    }

    /// <summary>While something is being changed the bars hold only what that needs.</summary>
    private void ShowWork()
    {
        var on = _work is not null;
        ToolRow.Clear();
        ToolRow.ColumnDefinitions.Clear();
        ShowTrailing();
        if (!on)
        {
            BuildTools();
            return;
        }
        if (!IsPdf)
        {
            ToolRow.Add(new Label
            {
                Text = _opened!.Document.IsSheet ? T("Tap a cell to change it") : _opened.Document.IsSlides ? T("Tap a text to change it") : T("Tap a paragraph to change it"),
                Style = (Style)Application.Current!.Resources["Second"],
                HorizontalTextAlignment = TextAlignment.Center,
                VerticalOptions = LayoutOptions.Center,
                MinimumHeightRequest = ThemeCatalog.Token("size", "h-control"),
                VerticalTextAlignment = TextAlignment.Center
            });
            return;
        }
        var draw = CommandBar.Button(Icons.Draw, T("Draw"), DrawAsync);
        if (_drawing)
        {
            draw.SetDynamicResource(BackgroundColorProperty, "Fill");
            SemanticProperties.SetDescription(draw, T("Draw") + ", " + T("selected"));
        }
        View[] tools = [CommandBar.Button(Icons.Sign, T("Sign"), SignAsync), CommandBar.Button(Icons.Text, T("Text"), WriteOnPageAsync),
            CommandBar.Button(Icons.Check, T("Tick"), () => AddMarkAsync(PageStamps.Tick)), draw];
        foreach (var tool in tools)
        {
            ToolRow.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            ToolRow.Add(tool, ToolRow.ColumnDefinitions.Count - 1);
        }
    }

    /// <summary>Find and change while reading; undo and save while changing.</summary>
    private void ShowTrailing()
    {
        if (_work is not { } work)
        {
            var row = new HorizontalStackLayout();
            if (_opened?.Document.HasText == true)
                row.Add(Pressable.Quiet(Icons.Make(Icons.Search), T("Find in document"), () => SetFinding(true)));
            if (CanChange)
                row.Add(Pressable.Quiet(Icons.Make(IsPdf ? Icons.Sign : Icons.Edit), ChangeLabel, () => _ = StartChangingAsync()));
            Top.Trailing = row.Count > 0 ? row : null;
            return;
        }
        var undo = Pressable.Quiet(Icons.Make(Icons.Undo), T("Undo"), () => _ = UndoAsync());
        undo.Opacity = work.Changed ? 1 : 0.4;
        var save = new Pressable(SaveWorkAsync)
        {
            HeightRequest = ThemeCatalog.Token("size", "h-control"),
            Padding = (Thickness)Application.Current!.Resources["InsetButtonSmall"],
            Opacity = work.Changed ? 1 : 0.4,
            Content = new Label { Text = T("Save"), Style = (Style)Application.Current.Resources["LinkText"] }
        };
        SemanticProperties.SetDescription(save, T("Save"));
        Top.Trailing = new HorizontalStackLayout { Children = { undo, save } };
    }

    // Word, PowerPoint and Excel

    private async Task EditParagraphAsync(int paragraph)
    {
        if (_work is not { } work || _opened is not { } opened || _applying)
            return;
        var (kind, now) = (opened.Document.Kind, work.Now);
        var text = await Task.Run(() => TextEditor.TextOf(kind, now, paragraph));
        (string Icon, string Label)[] options = [(Icons.Plus, T("Add a paragraph below")), (Icons.Delete, T("Delete this paragraph"))];
        var looks = TextEditor.LooksOf(opened.Document.Model!, paragraph, text.Length);
        LetterLook[]? wanted = null;
        string typed;
        int option;
        if (looks is null)
        {
            if (await BottomSheet.WriteAsync(this, T("Change the text"), text, T("Done"), T("Text of the paragraph"), null, options) is not { } plain)
                return;
            (typed, option) = plain;
        }
        else
        {
            if (await BottomSheet.WriteAsync(this, T("Change the text"), text, looks, T("Done"), T("Text of the paragraph"), options) is not { } rich)
                return;
            (typed, wanted, option) = rich;
        }
        if (option == 1)
        {
            await ApplyAsync(w => w.Texts.Add(new TextEdit(TextChange.Delete, paragraph)));
            return;
        }
        // New letters take the look of those beside them in the file, so what differs is known only once they are in it.
        var changes = wanted is null || !wanted.Concat(looks!).Any(l => l != 0) ? [] : await Task.Run(() =>
        {
            if (typed == text)
                return TextEditor.Changes(looks!, wanted);
            var with = DocumentLoader.Load(new MemoryStream(TextEditor.Apply(kind, now, [new TextEdit(TextChange.Replace, paragraph, typed)])), opened.Entry.DisplayName).Model!;
            return TextEditor.LooksOf(with, paragraph, typed.Length) is { } first ? TextEditor.Changes(first, wanted) : [];
        });
        if ((typed != text || changes.Count > 0) && !await ApplyAsync(w => w.Texts.Add(new TextEdit(TextChange.Replace, paragraph, typed, changes)), paragraph))
            return;
        if (option == 0 && await BottomSheet.WriteAsync(this, T("New paragraph"), "", T("Add"), T("Text of the paragraph")) is { Text.Length: > 0 } added)
            await ApplyAsync(w => w.Texts.Add(new TextEdit(TextChange.AddBelow, paragraph, added.Text)));
    }

    private async Task EditCellAsync(int sheet, int row, int column)
    {
        if (_work is not { } work || _applying || _opened?.Document.Model?.Sheets.ElementAtOrDefault(sheet - 1) is not { } s || s.Rows.ElementAtOrDefault(row) is not { } at)
            return;
        var text = await Task.Run(() => XlsxEditor.Typed(work.Now, sheet - 1, at.Number, column));
        if (await BottomSheet.WriteAsync(this, T("Cell {0}", $"{Core.Documents.Sheet.Letter(column)}{at.Number}"), text, T("Done"), T("Number, text or =formula")) is not { } typed || typed.Text == text)
            return;
        await ApplyAsync(w => w.Cells.Add(new CellEdit(sheet - 1, at.Number, column, typed.Text)));
    }

    /// <summary>
    /// Takes a step and shows the file as it is after it. A step the file does not allow is taken back and the reason
    /// said. True when it went through.
    /// </summary>
    /// <param name="paragraph">The one paragraph that changed, when nothing else did. The rest of the page is left as it is.</param>
    private async Task<bool> ApplyAsync(Action<Work> step, int paragraph = -1)
    {
        if (_work is not { } work || _opened is not { } opened || _applying)
            return false;
        _applying = true;
        var (texts, cells) = (work.Texts.ToList(), work.Cells.ToList());
        step(work);
        try
        {
            var (bytes, unknown, doc) = await Task.Run(() =>
            {
                var sheet = opened.Document.IsSheet;
                var edited = sheet ? XlsxEditor.Apply(work.Original, work.Cells) : new SheetEdit(TextEditor.Apply(opened.Document.Kind, work.Original, work.Texts), 0);
                return (edited.File, edited.Unknown, DocumentLoader.Load(new MemoryStream(edited.File), opened.Entry.DisplayName));
            });
            if (_closed || _work != work)
                return false;
            var old = opened.Document.Model!;
            (work.Now, work.Unknown) = (bytes, unknown);
            _opened = opened with { Document = doc };
            ShowTrailing();
            if (doc.IsSheet)
            {
                doc.Model!.Sheets.ForEach(s => s.OpenForTyping());
                if (SameShape(old, doc.Model))
                    await Web.CallAsync("vnRowsAgain");
                else
                    await RenderAsync();
            }
            else if (doc.IsSlides)
            {
                // The step that was taken, or taken back, says which slide it was on.
                var place = (work.Texts.Count > texts.Count ? work.Texts : texts)[^1].Paragraph;
                if (doc.Model!.Slides.FirstOrDefault(s => s.Place == PptxEditor.SlideOf(place)) is { } slide)
                    await Web.CallAsync("vnPageAgain", slide.Number, await Task.Run(() => doc.PageHtml(slide.Number, _mode)));
            }
            else if (paragraph >= 0 && HtmlRenderer.Paragraph(doc.Model!, paragraph, _mode) is { } html)
            {
                await Web.CallAsync("vnParagraph", paragraph, html);
            }
            else
            {
                await RenderAsync();
            }
            return true;
        }
        catch (Exception ex)
        {
            work.Texts.Clear();
            work.Texts.AddRange(texts);
            work.Cells.Clear();
            work.Cells.AddRange(cells);
            _applying = false;
            await BottomSheet.AlertAsync(this, T("This was not changed"), DocumentService.Reason(ex));
            return false;
        }
        finally
        {
            _applying = false;
        }

        // The page has the headings, widths and number of rows of every sheet. It is made again only when they differ.
        static bool SameShape(Document a, Document b) => a.Sheets.Count == b.Sheets.Count && a.Sheets.Zip(b.Sheets).All(p =>
            p.First.Rows.Count == p.Second.Rows.Count && p.First.Header == p.Second.Header && p.First.Columns.SequenceEqual(p.Second.Columns)
            && (p.First.Header < 0 || p.First.Rows[..(p.First.Header + 1)].Zip(p.Second.Rows).All(r => r.First.Cells.Select(c => (c.Key, c.Value.Text)).SequenceEqual(r.Second.Cells.Select(c => (c.Key, c.Value.Text))))));
    }

    // Signing and writing on a PDF

    /// <summary>The signature drawn before, or a new one.</summary>
    private async Task SignAsync()
    {
        async Task New()
        {
            if (await BottomSheet.SignAsync(this) is not { } mark)
                return;
            await File.WriteAllTextAsync(SignaturePath, mark);
            await AddMarkAsync(mark);
        }
        if (!File.Exists(SignaturePath))
        {
            await New();
            return;
        }
        await BottomSheet.MenuAsync(this, T("Your signature"), null,
            new SheetOption(Icons.Sign, T("Use my signature"), async () => await AddMarkAsync(await File.ReadAllTextAsync(SignaturePath))),
            new SheetOption(Icons.Draw, T("Sign again"), New),
            new SheetOption(Icons.Delete, T("Delete my signature"), () =>
            {
                File.Delete(SignaturePath);
                _ = Notice.ShowAsync(this, T("Signature deleted from this phone"), above: Dock);
                return Task.CompletedTask;
            }));
    }

    private async Task WriteOnPageAsync()
    {
        var today = DateTime.Today.ToString("d MMM yyyy", Culture);
        if (await BottomSheet.WriteAsync(this, T("Write on the page"), "", T("Add"), T("Name, address or note"), null, (Icons.Calendar, today)) is not var (typed, option))
            return;
        var text = option == 0 ? today : typed.Trim();
        if (text.Length == 0)
            return;
#if ANDROID
        if (!PdfMarker.HasLetters(text))
        {
            if (Platforms.Android.ScanImages.WordsAsShape(text) is { } shape)
                await AddMarkAsync(shape);
            return;
        }
#endif
        await AddMarkAsync(PageStamps.Words(text));
    }

    private async Task AddMarkAsync(string mark)
    {
        if (_drawing)
            await DrawAsync();
        await Web.CallAsync("vnStampAdd", new PageMessages.Json(mark));
        if (Preferences.Default.Get("tip_mark_seen", false))
            return;
        Preferences.Default.Set("tip_mark_seen", true);
        _ = Notice.ShowAsync(this, T("Drag it to its place. Its corners change the size and colour, or remove it."), above: Dock);
    }

    private async Task DrawAsync()
    {
        _drawing = !_drawing;
        ShowWork();
        await Web.CallAsync("vnDraw", _drawing);
        if (_drawing)
            _ = Notice.ShowAsync(this, T("Draw with one finger. Tap Draw again to move the page."), above: Dock);
    }

    /// <summary>The page says that a mark was added, moved, changed or removed.</summary>
    private async Task OnStampedAsync()
    {
        if (_work is not { } work || await Web.CallAsync("vnStamps") is not { } marks || marks == work.Marks[^1])
            return;
        work.Marks.Add(marks);
        ShowTrailing();
    }

    // Undo, save and leave

    private async Task UndoAsync()
    {
        if (_work is not { Changed: true } work)
            return;
        if (IsPdf)
        {
            work.Marks.RemoveAt(work.Marks.Count - 1);
            await Web.CallAsync("vnSetStamps", new PageMessages.Json(work.Marks[^1]));
            ShowTrailing();
            return;
        }
        await ApplyAsync(w =>
        {
            if (w.Cells.Count > 0)
                w.Cells.RemoveAt(w.Cells.Count - 1);
            else if (w.Texts.Count > 0)
                w.Texts.RemoveAt(w.Texts.Count - 1);
        });
    }

    private static byte[] Result(Work work, bool pdf) => pdf ? PdfMarker.Apply(work.Original, PageStamps.Read(work.Marks[^1])) : work.Now;

    private async Task SaveWorkAsync()
    {
        if (_work is not { Changed: true } work || _opened is not { } opened || _applying)
            return;
        _applying = true;
        try
        {
            var pdf = IsPdf;
            var saved = await _docs.SaveEditedAsync(opened.Entry, await Task.Run(() => Result(work, pdf)));
            if (await _docs.OpenAsync(saved.Id) is not { } now)
                return;
            if (_closed)
            {
                now.Document.Dispose();
                return;
            }
            var unknown = work.Unknown;
            opened.Document.Dispose();
            ClosePages();
            _opened = now;
            _marks = await _repo.GetHighlightsAsync(now.Entry.Id);
            EndWork();
            Top.Title = now.Entry.DisplayName;
            await RenderAsync();
            _ = Notice.ShowAsync(this, unknown > 0
                    ? N(unknown, "Saved. 1 cell gets its new result when the file is opened in Excel.", "Saved. {0} cells get their new result when the file is opened in Excel.")
                    : T("Saved as {0}", now.Entry.DisplayName), T("Share"), ShareAsync, Dock);
        }
        catch (Exception ex)
        {
            await BottomSheet.AlertAsync(this, T("This file could not be saved"), DocumentService.Reason(ex));
        }
        finally
        {
            _applying = false;
        }
    }

    private void EndWork()
    {
        _work = null;
        _drawing = false;
        ShowWork();
    }

    /// <summary>Back while changing asks what to do with the changes. True when there is something to ask or to put away.</summary>
    private bool LeaveWork()
    {
        if (_work is not { } work)
            return false;
        if (!work.Changed)
        {
            _ = Stop();
            return true;
        }
        _ = BottomSheet.MenuAsync(this, T("Save your changes?"), null,
            new SheetOption(Icons.Save, T("Save"), SaveWorkAsync),
            new SheetOption(Icons.Delete, T("Leave without saving"), Stop));
        return true;

        async Task Stop()
        {
            var changed = work.Texts.Count + work.Cells.Count > 0;
            EndWork();
            if (IsPdf)
                await Web.CallAsync("vnMarking", false);
            else if (!changed && !_opened!.Document.IsSheet)
                await Web.CallAsync("vnEditing", false);
            else
                await ReadAgainAsync();
        }
    }

    private async Task ReadAgainAsync()
    {
        if (_opened is not { } opened || await _docs.OpenAsync(opened.Entry.Id) is not { } again)
            return;
        opened.Document.Dispose();
        _opened = again;
        await RenderAsync();
    }

    /// <summary>Another file was opened from a chat while this one had changes: they are kept in the copy, not lost.</summary>
    private void KeepWork()
    {
        if (_work is not { Changed: true } work || _opened is not { } opened || _applying)
            return;
        var pdf = IsPdf;
        _work = null;
        _ = Task.Run(async () =>
        {
            try
            {
                await _docs.SaveEditedAsync(opened.Entry, Result(work, pdf));
            }
            catch (Exception)
            {
                // There is no page left to say so on. The received file is unchanged.
            }
        });
    }

    // Printing

    /// <summary>A locked PDF cannot be handed to the printer.</summary>
    private bool CanPrint => _opened is { } o && (o.Document.Pdf is null || o.Password is null);

    private async Task PrintAsync()
    {
#if ANDROID
        if (_opened is not { } opened)
            return;
        var name = Path.GetFileNameWithoutExtension(opened.Entry.DisplayName);
        if (opened.Document.Pdf is { } pdf)
        {
            Platforms.Android.Printing.Pdf(opened.Entry.Uri, name, pdf.Pages.Count);
            return;
        }
        var (html, sideways) = await Task.Run(() => HtmlRenderer.ForPrint(opened.Document, ThemeCatalog.Get("Daylight")));
        Platforms.Android.Printing.Html(html, name, sideways);
#else
        await Task.CompletedTask;
#endif
    }
}
