using System.Collections.ObjectModel;
using System.ComponentModel;
using VisaryNotes.App.Controls;
using VisaryNotes.App.Services;
using VisaryNotes.Core.Data;
using VisaryNotes.Core.Theming;
using static VisaryNotes.Core.Localization.L;

namespace VisaryNotes.App.Pages;

/// <summary>One Library row. Selection state changes in place, so it notifies.</summary>
public sealed class LibraryRow : INotifyPropertyChanged
{
    private bool _isSelecting;
    private bool _isSelected;

    public required LibraryItem Item { get; init; }
    public required double RowHeight { get; init; }
    public required bool ShowSnippet { get; init; }

    public event PropertyChangedEventHandler? PropertyChanged;

    // The tile before it says what kind of file it is, so the ending is left out.
    public string Title => Item.IsDocument ? Path.GetFileNameWithoutExtension(Item.Title) : Item.Title;
    public string Snippet => Item.Snippet;
    /// <summary>What was searched for, to mark it in the line below the name.</summary>
    public string Query { get; init; } = "";
    // A task shows when it is due; an overdue one says so in words and in ink, not by colour alone.
    public string DateText => Item.IsTask
        ? Item.Due is { } due ? due < DateTime.Now ? T("Late, {0}", BottomSheet.When(due)) : BottomSheet.When(due) : ""
        : FormatDate(Item.UpdatedAt);
    public Color DateInk => Item.IsTask && Item.Due < DateTime.Now ? ThemeService.Res("Ink") : ThemeService.Res("Soft");
    public string MoreLabel => T("More actions for {0}", Title);

    // A document says its type in a word and a colour. A note has an icon, or a pin when it is kept at the top.
    public string Tile => Item.IsDocument ? Item.Badge : Item.Pinned ? Icons.Pin : Icons.Notes;
    public string TileFont => Item.IsDocument ? "FigtreeSemiBold" : "Icons";
    public double TileSize => ThemeCatalog.Token("size", "icon") * (Item.IsDocument ? 0.5 : 0.85);
    public bool TileSpeaks => Item.IsDocument;
    public Color TileInk => ThemeService.Res(!Item.IsDocument ? "Soft" : Item.Badge switch
    {
        "DOCX" or "DOC" or "ODT" or "RTF" => "Kind-word",
        "XLSX" or "XLS" or "CSV" => "Kind-sheet",
        "PPTX" or "PPT" => "Kind-slides",
        "PDF" => "Kind-pdf",
        _ => "Ink"
    });

    public bool ShowBox => _isSelecting || Item.IsTask;
    public bool ShowTile => !ShowBox;
    public string Box => _isSelected ? Icons.BoxOn : Icons.BoxOff;
    public Color BoxInk => ThemeService.Res(_isSelected ? "Accent" : "Ink");

    public bool IsSelecting
    {
        get => _isSelecting;
        set => Set(ref _isSelecting, value);
    }

    public bool NotSelecting => !_isSelecting;

    // The more button gives the row its right margin; without it the row needs its own.
    public Thickness RowPadding => (Thickness)Application.Current!.Resources[_isSelecting ? "InsetRow" : "InsetRowLead"];

    public bool IsSelected
    {
        get => _isSelected;
        set => Set(ref _isSelected, value);
    }

    /// <summary>Every derived property depends on these two flags, so all bindings refresh together.</summary>
    private void Set(ref bool field, bool value)
    {
        if (field == value)
            return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }

    public static string FormatDate(DateTime utc)
    {
        var local = utc.ToLocalTime();
        var today = DateTime.Today;
        if (local.Date == today) return LanguageService.Time(local);
        if (local.Date == today.AddDays(-1)) return T("Yesterday");
        if (local.Date > today.AddDays(-7)) return local.ToString("ddd", Culture);
        return local.ToString(local.Year == today.Year ? "d MMM" : "d MMM yyyy", Culture);
    }
}

public partial class LibraryPage : ContentPage
{
    // Tasks took the place of Linked, which is rarely used on its own; linked notes still show under Notes.
    private readonly (string Label, LibraryFilter Filter)[] _tabs =
        [(T("All"), LibraryFilter.All), (T("Notes"), LibraryFilter.Notes), (T("Docs"), LibraryFilter.Documents), (T("Tasks"), LibraryFilter.Tasks), (T("Trash"), LibraryFilter.Trash)];

    private readonly LibraryRepository _repo;
    private readonly SettingsService _settings;
    private readonly ThemeService _themes;
    private readonly DocumentService _docs;
    private LibraryFilter _filter = LibraryFilter.All;
    private ObservableCollection<LibraryRow> _rows = [];
    /// <summary>The file on the Continue card. It has no row of its own while the card shows.</summary>
    private LibraryRow? _continue;
    private bool _selecting;
    /// <summary>Selection mode started from search results, and goes back to them.</summary>
    private bool _searching;
    private int _search;

    public LibraryPage(LibraryRepository repo, SettingsService settings, ThemeService themes, DocumentService docs)
    {
        _repo = repo;
        _settings = settings;
        _themes = themes;
        _docs = docs;
        InitializeComponent();

        Header.Trailing = Pressable.Quiet(Icons.Make(Icons.Settings), T("Settings"), () => _ = Go.ToAsync("settings"));
        CancelSearch.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(async () => await SetSearching(false)) });
        ContinueMore.Content = Icons.Make(Icons.MoreVertical, "Soft");
        ContinueMore.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(async () => await ContinueActionsAsync()) });

        Filters.SetItems(_tabs.Select(t => t.Label).ToList(), 0);
        Filters.SelectedChanged += async (_, i) =>
        {
            _filter = _tabs[i].Filter;
            await LoadAsync();
        };
        SearchEntry.TextChanged += async (_, e) => await SearchAsync(e.NewTextValue);
        ThemeService.Follow(List, () =>
        {
            List.ItemsSource = null;
            List.ItemsSource = _rows;
        });

        EmptyImport.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(async () => await ImportMarkdownAsync()) });

        SelectClose.Content = Icons.Make(Icons.Close);
        SelectClose.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(() => SetSelecting(false)) });
        SelectAll.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(ToggleSelectAll) });
    }

    /// <summary>Once per start of the app, whichever Library page comes first.</summary>
    private static bool _started;

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        _docs.Changed += OnDocumentsChanged;
        await ReloadAsync();
        StartTime.Mark();
        if (_started)
            return;
        _started = true;
        if (ScanPage.HasUnfinished)
            _ = Notice.ShowAsync(this, T("A scan was not saved"), T("Continue"), () => Go.ToAsync("scan"), Dock);
        await ReminderService.AskForSavedRemindersAsync(_repo);
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        _docs.Changed -= OnDocumentsChanged;
    }

    private async void OnDocumentsChanged()
    {
        if (!_selecting)
            await ReloadAsync();
    }

    /// <summary>What a notice from outside this page sits above.</summary>
    public View NoticeAnchor => Dock;

    /// <summary>Shows the list again as it was: a search stays a search.</summary>
    private Task ReloadAsync() => SearchBar.IsVisible ? SearchAsync(SearchEntry.Text) : LoadAsync();

    private void BuildCommands()
    {
        var search = new BarAction(Icons.Search, T("Search"), () => SetSearching(true));
        BarAction[] actions = _selecting ? SelectionActions() : _filter switch
        {
            LibraryFilter.Trash => _rows.Count == 0 ? [] : [new BarAction(Icons.Delete, T("Empty Trash"), EmptyTrashAsync)],
            LibraryFilter.Tasks => [new BarAction(Icons.Folder, T("Open file"), OpenFileAsync), new BarAction(Icons.Plus, T("New task"), NewTaskAsync, IsPrimary: true), search],
            _ => [new BarAction(Icons.Folder, T("Open file"), OpenFileAsync), new BarAction(Icons.Plus, T("New note"), () => Go.ToAsync("editor"), IsPrimary: true),
                new BarAction(Icons.Scan, T("Scan"), () => Go.ToAsync("scan")), search]
        };
        Commands.IsVisible = actions.Length > 0 && !SearchBar.IsVisible;
        if (actions.Length > 0)
            Commands.SetActions(actions);
    }

    private async Task LoadAsync()
    {
        var items = await _repo.GetLibraryAsync(_filter);
        var cont = await _repo.GetContinueReadingAsync();
        Show(items, _filter is LibraryFilter.All or LibraryFilter.Documents ? cont?.Id : null);
        if (cont is not null)
        {
            ContinueTrack.ColumnDefinitions = [new(new GridLength(Math.Max(0.01, cont.Progress), GridUnitType.Star)), new(new GridLength(Math.Max(0.01, 1 - cont.Progress), GridUnitType.Star))];
        }
#if ANDROID
        Platforms.Android.Widgets.WidgetActions.PublishReading(cont?.DisplayName, cont?.Progress ?? 0);
#endif

        var (notes, docs) = await _repo.CountsAsync();
        // An empty list says so in words below; a count of nothing adds nothing.
        Header.Caption = items.Count == 0 ? "" : _filter switch
        {
            LibraryFilter.Trash => N(items.Count, "1 deleted note", "{0} deleted notes"),
            LibraryFilter.Tasks => N(items.Count, "1 open task", "{0} open tasks"),
            LibraryFilter.Notes => N(notes, "1 note", "{0} notes"),
            LibraryFilter.Documents => N(docs, "1 document", "{0} documents"),
            _ => N(notes, "1 note", "{0} notes") + ", " + N(docs, "1 document", "{0} documents")
        };
        EmptyText.IsVisible = items.Count == 0 && _filter is not (LibraryFilter.Trash or LibraryFilter.Tasks);
        Say(_filter switch
        {
            LibraryFilter.Tasks when items.Count == 0 => T("No open tasks. Add one with New task, or start a checklist in any note. Give a task a time and you get a reminder."),
            LibraryFilter.Trash when items.Count == 0 => T("Trash is empty. Deleted notes stay here for 30 days."),
            LibraryFilter.Trash => T("Deleted notes stay here for 30 days, then they are deleted for good. Tap a note to restore it."),
            _ => ""
        });
    }

    private void Say(string message)
    {
        Message.Text = message;
        Message.IsVisible = message.Length > 0;
    }

    private void Show(IReadOnlyList<LibraryItem> items, int? continueId = null, string query = "")
    {
        var height = _settings.RowHeight;
        var snippet = _settings.Density != Density.Dense;
        var rows = items.Select(i => new LibraryRow { Item = i, Query = query, RowHeight = height, ShowSnippet = snippet && i.Snippet.Length > 0, IsSelecting = _selecting }).ToList();
        _continue = _selecting ? null : rows.FirstOrDefault(r => r.Item.IsDocument && r.Item.Id == continueId);
        ContinueCard.IsVisible = _continue is not null;
        if (_continue is not null)
        {
            rows.Remove(_continue);
            ContinueTitle.Text = _continue.Title;
            ContinueNote.Text = _continue.Snippet;
            SemanticProperties.SetDescription(ContinueMore, _continue.MoreLabel);
        }
        _rows = new ObservableCollection<LibraryRow>(rows);
        List.ItemsSource = _rows;
        BuildCommands();
        UpdateSelection();
    }

    private async void OnContinueTapped(object? sender, EventArgs e)
    {
        if (_continue is { } row)
            await Go.ToAsync(Route(row.Item));
    }

    private async void OnContinueLongPressed(object? sender, EventArgs e) => await ContinueActionsAsync();

    private Task ContinueActionsAsync() => _continue is { } row ? ActionsAsync(row) : Task.CompletedTask;

    private async Task SearchAsync(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            await LoadAsync();
            return;
        }
        // Answers can overtake each other while typing; only the last question counts.
        var search = ++_search;
        var found = await _repo.SearchAsync(text);
        if (search != _search || !SearchBar.IsVisible)
            return;
        EmptyText.IsVisible = false;
        Show(found, query: text);
        Header.Caption = N(found.Count, "1 result", "{0} results");
        Say(found.Count > 0 ? "" : T("Nothing found. Search looks at names and at the words inside notes and documents."));
    }

    private async Task SetSearching(bool on)
    {
        _search++;
        if (!on)
            SearchEntry.PutAway();
        SearchBar.IsVisible = on;
        // Search looks everywhere, whichever tab it starts from.
        FilterBar.IsVisible = !on;
        Header.HasLine = on;
        BuildCommands();
        if (on)
        {
            SearchEntry.Focus();
        }
        else
        {
            SearchEntry.Text = "";
            await LoadAsync();
        }
    }

    private async Task OpenFileAsync()
    {
        try
        {
            if (await _docs.PickAsync() is { Count: > 0 } files)
                await App.TakeInAsync(files);
        }
        catch (Exception ex)
        {
            await BottomSheet.AlertAsync(this, T("This file could not be opened"), DocumentService.Reason(ex));
        }
    }

    private async void OnRowTapped(object? sender, EventArgs e)
    {
        if ((sender as BindableObject)?.BindingContext is not LibraryRow row)
            return;
        if (row.Item.IsTask)
        {
            await CompleteTaskAsync(row.Item);
            return;
        }
        if (_selecting)
        {
            ToggleRow(row);
            return;
        }
        if (_filter == LibraryFilter.Trash)
        {
            await TrashActionsAsync(row.Item);
            return;
        }
        await Go.ToAsync(Route(row.Item));
    }

    /// <summary>Notes open to read; Edit is one tap away. A new note opens to write.</summary>
    private static string Route(LibraryItem item) => item.IsDocument
        ? $"reader?doc={item.Id}" + (item.Find is { } words ? "&find=" + Uri.EscapeDataString(words) : "")
        : $"editor?note={item.Id}&mode=view";

    private async void OnMoreTapped(object? sender, TappedEventArgs e)
    {
        if ((sender as BindableObject)?.BindingContext is LibraryRow row)
            await ActionsAsync(row);
    }

    /// <summary>A long press opens the same actions as the more button; in selection mode it selects.</summary>
    private async void OnRowLongPressed(object? sender, EventArgs e)
    {
        if ((sender as BindableObject)?.BindingContext is not LibraryRow row)
            return;
        if (_selecting)
        {
            ToggleRow(row);
            return;
        }
        await ActionsAsync(row);
    }

    /// <summary>Row actions in a sheet. Every removal can be undone from the notice that follows.</summary>
    private async Task ActionsAsync(LibraryRow row)
    {
        var item = row.Item;
        if (_filter == LibraryFilter.Trash)
        {
            await TrashActionsAsync(item);
            return;
        }
        if (item.IsTask)
        {
            await TaskActionsAsync(item);
            return;
        }
        await BottomSheet.MenuAsync(this, row.Title, item.IsDocument ? item.Snippet : null,
            item.IsDocument ? null : new SheetOption(Icons.Edit, T("Edit"), () => Go.ToAsync($"editor?note={item.Id}")),
            new SheetOption(Icons.Rename, T("Rename"), () => RenameAsync(item)),
            item.IsDocument ? new SheetOption(Icons.Share, T("Share file"), () => ShareAsync(item)) : new SheetOption(item.Pinned ? Icons.Unpin : Icons.Pin, item.Pinned ? T("Unpin") : T("Pin to top"), async () =>
            {
                await _repo.SetPinnedAsync(item.Id, !item.Pinned);
                await ReloadAsync();
            }),
            new SheetOption(Icons.Select, T("Select several"), () => StartSelecting(item)),
            new SheetOption(Icons.Delete, item.IsDocument ? T("Remove from Library") : T("Delete note"), () => RemoveAsync([item])));
    }

    private async Task ShareAsync(LibraryItem item)
    {
        if (await _repo.GetDocumentAsync(item.Id) is { } doc && File.Exists(doc.Uri))
            await DocumentService.ShareAsync(doc);
    }

    /// <summary>
    /// A note's name is its first heading, so renaming changes that heading. A document keeps its file as it is;
    /// only the name shown in the Library changes.
    /// </summary>
    private async Task RenameAsync(LibraryItem item)
    {
        var current = item.IsDocument ? Path.GetFileNameWithoutExtension(item.Title) : item.Title;
        var name = await BottomSheet.PromptAsync(this, item.IsDocument ? T("Rename document") : T("Rename note"), current, T("Rename"),
            item.IsDocument ? T("Name in your Library") : T("Note title"));
        if (name is null || name == current)
            return;
        if (item.IsDocument)
            await _repo.RenameDocumentAsync(item.Id, name);
        else
            await _repo.RenameNoteAsync(item.Id, name);
        await ReloadAsync();
        _ = Notice.ShowAsync(this, T("Renamed"), above: Dock);
    }

    // Tasks

    private async Task NewTaskAsync()
    {
        var text = await BottomSheet.PromptAsync(this, T("New task"), "", T("Next"), T("What needs doing"));
        if (text is null)
            return;
        var when = await ReminderService.AskAsync(this, text, null, Dock);
        await _repo.AddTaskAsync(text, when?.At);
        await ReminderService.RescheduleAsync();
        await ReloadAsync();
        _ = Notice.ShowAsync(this, when?.At is { } at ? T("Task added. Reminder {0}", BottomSheet.When(at)) : T("Task added to your Tasks note"), above: Dock);
    }

    /// <summary>Ticks a task off; Undo puts it back.</summary>
    private async Task CompleteTaskAsync(LibraryItem item)
    {
        await _repo.ToggleTaskAsync(item.Id, item.TaskLine);
        await ReminderService.RescheduleAsync();
        await ReloadAsync();
        _ = Notice.ShowAsync(this, T("Task done"), T("Undo"), async () =>
        {
            await _repo.ToggleTaskAsync(item.Id, item.TaskLine);
            await ReminderService.RescheduleAsync();
            await ReloadAsync();
        }, Dock);
    }

    private async Task TaskActionsAsync(LibraryItem item)
    {
        await BottomSheet.MenuAsync(this, item.Title, T("In {0}", item.Snippet),
            new SheetOption(Icons.Check, T("Mark done"), () => CompleteTaskAsync(item)),
            new SheetOption(Icons.Alarm, item.Due is null ? T("Remind me") : T("Change reminder"), async () =>
            {
                if (await ReminderService.AskAsync(this, item.Title, item.Due, Dock) is not { } when)
                    return;
                await _repo.SetTaskDueAsync(item.Id, item.TaskLine, when.At);
                await ReminderService.RescheduleAsync();
                await ReloadAsync();
            }),
            new SheetOption(Icons.Notes, T("Open note"), () => Go.ToAsync($"editor?note={item.Id}&mode=view")));
    }

    private Task TrashActionsAsync(LibraryItem item) =>
        BottomSheet.MenuAsync(this, item.Title, item.Snippet,
            new SheetOption(Icons.Restore, T("Restore"), async () =>
            {
                await _repo.RestoreAsync(item.Id);
                await ReloadAsync();
                _ = Notice.ShowAsync(this, T("Note restored"), above: Dock);
            }),
            new SheetOption(Icons.Select, T("Select several"), () => StartSelecting(item)),
            new SheetOption(Icons.Delete, T("Delete forever"), () => DeleteForeverAsync([item])));

    // Selection mode: act on many rows at once.

    private void SetSelecting(bool on)
    {
        if (on == _selecting)
            return;
        _selecting = on;
        // The file on the Continue card can be chosen as well, so it is a row for as long as this lasts.
        if (_continue is { } first)
        {
            ContinueCard.IsVisible = !on;
            if (on)
                _rows.Insert(0, first);
            else
                _rows.Remove(first);
        }
        foreach (var r in _rows)
        {
            r.IsSelecting = on;
            if (!on)
                r.IsSelected = false;
        }
        if (on)
        {
            _searching = SearchBar.IsVisible;
            SearchEntry.PutAway();
        }
        SearchBar.IsVisible = !on && _searching;
        FilterBar.IsVisible = !on && !_searching;
        Header.IsVisible = !on;
        SelectHeader.IsVisible = on;
        BuildCommands();
        UpdateSelection();
    }

    /// <summary>Selection mode, starting with the row the user acted on.</summary>
    private Task StartSelecting(LibraryItem item)
    {
        SetSelecting(true);
        if (_rows.FirstOrDefault(r => r.Item == item) is { } row)
            ToggleRow(row);
        return Task.CompletedTask;
    }

    private void ToggleRow(LibraryRow row)
    {
        row.IsSelected = !row.IsSelected;
        BuildCommands();
        UpdateSelection();
    }

    private List<LibraryRow> Selected => _rows.Where(r => r.IsSelected).ToList();

    private BarAction[] SelectionActions()
    {
        if (_filter == LibraryFilter.Trash)
            return [new BarAction(Icons.Restore, T("Restore"), BulkSecondAsync), new BarAction(Icons.Delete, T("Delete forever"), BulkPrimaryAsync)];
        var notes = Selected.Where(r => !r.Item.IsDocument).ToList();
        var unpin = notes.Count > 0 && notes.All(r => r.Item.Pinned);
        var delete = new BarAction(Icons.Delete, T("Delete"), BulkPrimaryAsync);
        // In the order they are listed, which is the newest first, as the pages can still be moved.
        if (notes.Count == 0 && Selected is { Count: > 1 } several && several.All(r => r.Item.Badge == "PDF"))
            return [new BarAction(Icons.Pages, T("Join"), JoinAsync), delete];
        return notes.Count == 0 ? [delete] : [new BarAction(unpin ? Icons.Unpin : Icons.Pin, unpin ? T("Unpin") : T("Pin"), BulkSecondAsync), delete];
    }

    private void UpdateSelection()
    {
        var count = Selected.Count;
        SelectCount.Text = N(count, "1 selected", "{0} selected");
        // With nothing chosen the actions have nothing to act on.
        Commands.Opacity = _selecting && count == 0 ? 0.4 : 1;
    }

    private void ToggleSelectAll()
    {
        var all = _rows.All(r => r.IsSelected);
        foreach (var r in _rows)
            r.IsSelected = !all;
        BuildCommands();
        UpdateSelection();
    }

    private async Task JoinAsync()
    {
        var ids = string.Join(',', Selected.Select(r => r.Item.Id));
        SetSelecting(false);
        await Go.ToAsync($"pages?docs={ids}");
    }

    private async Task BulkPrimaryAsync()
    {
        var items = Selected.Select(r => r.Item).ToList();
        if (items.Count == 0)
            return;
        if (_filter == LibraryFilter.Trash)
            await DeleteForeverAsync(items);
        else
            await RemoveAsync(items);
    }

    private async Task BulkSecondAsync()
    {
        var items = Selected.Select(r => r.Item).ToList();
        if (items.Count == 0)
            return;
        if (_filter == LibraryFilter.Trash)
        {
            foreach (var item in items)
                await _repo.RestoreAsync(item.Id);
            SetSelecting(false);
            await ReloadAsync();
            _ = Notice.ShowAsync(this, N(items.Count, "1 note restored", "{0} notes restored"), above: Dock);
            return;
        }
        var notes = items.Where(i => !i.IsDocument).ToList();
        var pin = !notes.All(n => n.Pinned);
        foreach (var n in notes)
            await _repo.SetPinnedAsync(n.Id, pin);
        SetSelecting(false);
        await ReloadAsync();
    }

    /// <summary>Notes go to the Trash and documents leave the Library; both come back with Undo.</summary>
    private async Task RemoveAsync(IReadOnlyList<LibraryItem> items)
    {
        foreach (var item in items)
        {
            if (item.IsDocument)
                await _repo.RemoveFromLibraryAsync(item.Id);
            else
                await _repo.MoveToTrashAsync(item.Id);
        }
        SetSelecting(false);
        await ReloadAsync();
        var notes = items.Count(i => !i.IsDocument);
        var docs = items.Count - notes;
        var message = docs == 0 ? N(notes, "Note moved to Trash", "{0} notes moved to Trash")
            : notes == 0 ? N(docs, "Removed from Library. Highlights are kept.", "{0} documents removed. Highlights are kept.")
            : N(items.Count, "1 item removed", "{0} items removed");
        _ = Notice.ShowAsync(this, message, T("Undo"), async () =>
        {
            foreach (var item in items)
            {
                if (item.IsDocument)
                    await _repo.SaveToLibraryAsync(item.Id);
                else
                    await _repo.RestoreAsync(item.Id);
            }
            await ReloadAsync();
        }, Dock);
    }

    /// <summary>The one action that cannot be undone, so it asks first.</summary>
    private async Task DeleteForeverAsync(IReadOnlyList<LibraryItem> items)
    {
        var title = items.Count == 1 ? T("Delete \"{0}\" for good?", items[0].Title) : T("Delete {0} notes for good?", items.Count);
        if (!await BottomSheet.ConfirmAsync(this, title, T("This cannot be undone."), T("Delete forever")))
            return;
        foreach (var item in items)
            await _repo.DeleteForeverAsync(item.Id);
        SetSelecting(false);
        await ReloadAsync();
    }

    private async Task EmptyTrashAsync()
    {
        if (!await BottomSheet.ConfirmAsync(this, T("Empty Trash?"), T("Every note in the Trash is deleted for good. This cannot be undone."), T("Empty Trash")))
            return;
        var count = await _repo.EmptyTrashAsync();
        await ReloadAsync();
        _ = Notice.ShowAsync(this, N(count, "1 note deleted for good", "{0} notes deleted for good"), above: Dock);
    }

    private async Task ImportMarkdownAsync()
    {
        try
        {
            if (await _docs.ImportMarkdownAsync() is not { } count)
                return;
            await ReloadAsync();
            _ = Notice.ShowAsync(this, DocumentService.ImportedText(count), above: Dock);
        }
        catch (Exception ex)
        {
            await BottomSheet.AlertAsync(this, T("Import failed"), DocumentService.Reason(ex));
        }
    }

    /// <summary>Back closes an open sheet, then leaves selection mode or search, then leaves the page.</summary>
    protected override bool OnBackButtonPressed()
    {
        if (BottomSheet.Dismiss(this))
            return true;
        if (_selecting)
        {
            SetSelecting(false);
            return true;
        }
        if (SearchBar.IsVisible)
        {
            _ = SetSearching(false);
            return true;
        }
        return base.OnBackButtonPressed();
    }
}
