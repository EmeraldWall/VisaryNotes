using System.ComponentModel;
using VisaryNotes.App.Controls;
using VisaryNotes.App.Services;
using VisaryNotes.Core.Data;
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

    public string Title => Item.Title;
    public string Snippet => Item.Snippet;
    public string Badge => Item.Badge;
    // A task shows when it is due; an overdue one says so in words and in ink, not by colour alone.
    public string DateText => Item.IsTask
        ? Item.Due is { } due ? due < DateTime.Now ? T("Late, {0}", BottomSheet.When(due)) : BottomSheet.When(due) : ""
        : FormatDate(Item.UpdatedAt);
    public Color DateInk => Item.IsTask && Item.Due < DateTime.Now ? ThemeService.Res("Ink") : ThemeService.Res("Soft");
    public string MoreLabel => T("More actions for {0}", Item.Title);

    // Documents get a filled badge, notes an outlined one, so the two kinds differ without relying on colour.
    public Color BadgeFill => Item.IsDocument ? ThemeService.Res("Ink") : Colors.Transparent;
    public Color BadgeInk => Item.IsDocument ? ThemeService.Res("Paper") : ThemeService.Res("Ink");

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

    // Selected rows: a filled check box and a tinted row, so selection never depends on colour alone.
    public Color CheckFill => _isSelected ? ThemeService.Res("Ink") : Colors.Transparent;
    public Color RowFill => _isSelected ? ThemeService.Res("Selection") : ThemeService.Res("Paper");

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
    private int? _continueId;
    private List<LibraryRow> _rows = [];
    private bool _selecting;
    private int _search;

    public LibraryPage(LibraryRepository repo, SettingsService settings, ThemeService themes, DocumentService docs)
    {
        _repo = repo;
        _settings = settings;
        _themes = themes;
        _docs = docs;
        InitializeComponent();

        SettingsButton.Content = Icons.Make(Icons.Settings);
        SettingsButton.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(async () => await Go.ToAsync("settings")) });
        CancelSearch.Content = Icons.Make(Icons.Close);
        CancelSearch.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(async () => await SetSearching(false)) });
        ContinueRow.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(async () =>
        {
            if (_continueId is { } id)
                await Go.ToAsync($"reader?doc={id}");
        }) });

        Filters.SetItems(_tabs.Select(t => t.Label).ToList(), 0);
        Filters.SelectedChanged += async (_, i) =>
        {
            _filter = _tabs[i].Filter;
            BuildPill();
            await LoadAsync();
        };
        SearchEntry.TextChanged += async (_, e) => await SearchAsync(e.NewTextValue);
        ThemeService.Follow(List, () => List.ItemsSource = _rows.ToList());

        EmptyImport.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(async () => await ImportMarkdownAsync()) });
        EmptyTrash.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(async () => await EmptyTrashAsync()) });

        SelectClose.Content = Icons.Make(Icons.Close);
        SelectClose.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(() => SetSelecting(false)) });
        SelectAll.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(ToggleSelectAll) });
        SelectPrimary.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(async () => await BulkPrimaryAsync()) });
        SelectSecond.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(async () => await BulkSecondAsync()) });
    }

    /// <summary>Once per start of the app, whichever Library page comes first.</summary>
    private static bool _started;

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        _docs.Changed += OnDocumentsChanged;
        BuildPill();
        await ReloadAsync();
        StartTime.Mark();
        if (_started)
            return;
        _started = true;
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
    private Task ReloadAsync() => SearchRow.IsVisible ? SearchAsync(SearchEntry.Text) : LoadAsync();

    private void BuildPill()
    {
        Pill.SetActions(
        [
            new PillAction(Icons.Folder, T("Open file"), OpenFileAsync),
            _filter == LibraryFilter.Tasks
                ? new PillAction(Icons.Plus, T("New task"), NewTaskAsync, IsPrimary: true)
                : new PillAction(Icons.Plus, T("New note"), () => Go.ToAsync("editor"), IsPrimary: true),
            new PillAction(Icons.Search, T("Search"), () => SetSearching(true))
        ]);
    }

    private async Task LoadAsync()
    {
        var items = await _repo.GetLibraryAsync(_filter);
        Show(items);
        var (notes, docs) = await _repo.CountsAsync();
        Counts.Text = N(notes, "1 note", "{0} notes") + ", " + N(docs, "1 document", "{0} documents");

        var cont = await _repo.GetContinueReadingAsync();
        _continueId = cont?.Id;
        ContinueRow.IsVisible = cont is not null && _filter is LibraryFilter.All or LibraryFilter.Documents;
        if (cont is not null)
        {
            ContinueBadge.Text = Core.Documents.DocumentLoader.Badge(cont.Kind);
            ContinueTitle.Text = T("Continue: {0}", Path.GetFileNameWithoutExtension(cont.DisplayName));
            ContinueProgress.Text = $"{Math.Round(cont.Progress * 100)}%";
            ContinueBar.WidthRequest = Math.Max(4, (Width - 96) * cont.Progress);
            ContinueRow.SetDynamicResource(BackgroundColorProperty, "Fill");
        }
#if ANDROID
        Platforms.Android.Widgets.WidgetActions.PublishReading(cont?.DisplayName, cont?.Progress ?? 0);
#endif

        var trash = _filter == LibraryFilter.Trash;
        var tasks = _filter == LibraryFilter.Tasks;
        if (tasks)
            Counts.Text = N(items.Count, "1 open task", "{0} open tasks");
        EmptyText.IsVisible = !trash && !tasks && items.Count == 0 && cont is null;
        TrashHeader.IsVisible = trash || tasks && items.Count == 0;
        EmptyTrash.IsVisible = trash && items.Count > 0;
        TrashText.Text = tasks
            ? T("No open tasks. Add one with New task, or start a checklist in any note. Give a task a time and you get a reminder.")
            : items.Count == 0
                ? T("Trash is empty. Deleted notes wait here for 30 days, so a mistake is never final.")
                : T("Deleted notes wait here for 30 days, then they are deleted for good. Tap a note to restore it.");
    }

    private void Show(IReadOnlyList<LibraryItem> items)
    {
        var height = _settings.RowHeight;
        var snippet = _settings.Density != Density.Dense;
        _rows = items.Select(i => new LibraryRow { Item = i, RowHeight = height, ShowSnippet = snippet, IsSelecting = _selecting }).ToList();
        List.ItemsSource = _rows;
        UpdateSelectionBar();
    }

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
        if (search != _search || !SearchRow.IsVisible)
            return;
        ContinueRow.IsVisible = EmptyText.IsVisible = false;
        Show(found);
        TrashHeader.IsVisible = found.Count == 0;
        EmptyTrash.IsVisible = false;
        TrashText.Text = T("Nothing found. Search looks at names and at the words inside notes and documents.");
    }

    private async Task SetSearching(bool on)
    {
        _search++;
        if (!on)
            SearchEntry.PutAway();
        Pill.IsVisible = !on;
        SearchRow.IsVisible = on;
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
        await BottomSheet.MenuAsync(this, item.Title, item.IsDocument ? item.Snippet : null,
            item.IsDocument ? null : new SheetOption(T("Edit"), () => Go.ToAsync($"editor?note={item.Id}")),
            new SheetOption(T("Rename"), () => RenameAsync(item)),
            item.IsDocument ? new SheetOption(T("Share file"), () => ShareAsync(item)) : new SheetOption(item.Pinned ? T("Unpin") : T("Pin to top"), async () =>
            {
                await _repo.SetPinnedAsync(item.Id, !item.Pinned);
                await ReloadAsync();
            }),
            new SheetOption(T("Select several"), () => StartSelecting(item)),
            new SheetOption(item.IsDocument ? T("Remove from Library") : T("Delete note"), () => RemoveAsync([item])));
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
        await LoadAsync();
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
        await LoadAsync();
        _ = Notice.ShowAsync(this, when?.At is { } at ? T("Task added. Reminder {0}", BottomSheet.When(at)) : T("Task added to your Tasks note"), above: Dock);
    }

    /// <summary>Ticks a task off; Undo puts it back.</summary>
    private async Task CompleteTaskAsync(LibraryItem item)
    {
        await _repo.ToggleTaskAsync(item.Id, item.TaskLine);
        await ReminderService.RescheduleAsync();
        await LoadAsync();
        _ = Notice.ShowAsync(this, T("Task done"), T("Undo"), async () =>
        {
            await _repo.ToggleTaskAsync(item.Id, item.TaskLine);
            await ReminderService.RescheduleAsync();
            await LoadAsync();
        }, Dock);
    }

    private async Task TaskActionsAsync(LibraryItem item)
    {
        await BottomSheet.MenuAsync(this, item.Title, T("In {0}", item.Snippet),
            new SheetOption(T("Mark done"), () => CompleteTaskAsync(item)),
            new SheetOption(item.Due is null ? T("Remind me") : T("Change reminder"), async () =>
            {
                if (await ReminderService.AskAsync(this, item.Title, item.Due, Dock) is not { } when)
                    return;
                await _repo.SetTaskDueAsync(item.Id, item.TaskLine, when.At);
                await ReminderService.RescheduleAsync();
                await LoadAsync();
            }),
            new SheetOption(T("Open note"), () => Go.ToAsync($"editor?note={item.Id}&mode=view")));
    }

    private Task TrashActionsAsync(LibraryItem item) =>
        BottomSheet.MenuAsync(this, item.Title, item.Snippet,
            new SheetOption(T("Restore"), async () =>
            {
                await _repo.RestoreAsync(item.Id);
                await LoadAsync();
                _ = Notice.ShowAsync(this, T("Note restored"), above: Dock);
            }),
            new SheetOption(T("Select several"), () => StartSelecting(item)),
            new SheetOption(T("Delete forever"), () => DeleteForeverAsync([item])));

    // Selection mode: act on many rows at once.

    private void SetSelecting(bool on)
    {
        _selecting = on;
        foreach (var r in _rows)
        {
            r.IsSelecting = on;
            if (!on)
                r.IsSelected = false;
        }
        PillRow.IsVisible = !on;
        FilterBar.IsVisible = !on;
        SelectBar.IsVisible = on;
        UpdateSelectionBar();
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
        UpdateSelectionBar();
    }

    private List<LibraryRow> Selected => _rows.Where(r => r.IsSelected).ToList();

    private void UpdateSelectionBar()
    {
        if (!_selecting)
            return;
        var selected = Selected;
        SelectCount.Text = N(selected.Count, "1 selected", "{0} selected");
        if (_filter == LibraryFilter.Trash)
        {
            SelectSecondText.Text = T("Restore");
            SelectPrimaryText.Text = T("Delete forever");
        }
        else
        {
            var notes = selected.Where(r => !r.Item.IsDocument).ToList();
            SelectSecondText.Text = notes.Count > 0 && notes.All(r => r.Item.Pinned) ? T("Unpin") : T("Pin");
            SelectSecond.IsVisible = notes.Count > 0;
            SelectPrimaryText.Text = T("Delete");
        }
        SelectPrimary.Opacity = selected.Count > 0 ? 1 : 0.4;
        SelectSecond.Opacity = selected.Count > 0 ? 1 : 0.4;
        SemanticProperties.SetDescription(SelectPrimary, SelectPrimaryText.Text);
        SemanticProperties.SetDescription(SelectSecond, SelectSecondText.Text);
    }

    private void ToggleSelectAll()
    {
        var all = _rows.All(r => r.IsSelected);
        foreach (var r in _rows)
            r.IsSelected = !all;
        UpdateSelectionBar();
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
            await LoadAsync();
            _ = Notice.ShowAsync(this, N(items.Count, "1 note restored", "{0} notes restored"), above: Dock);
            return;
        }
        var notes = items.Where(i => !i.IsDocument).ToList();
        var pin = !notes.All(n => n.Pinned);
        foreach (var n in notes)
            await _repo.SetPinnedAsync(n.Id, pin);
        SetSelecting(false);
        await LoadAsync();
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
        await LoadAsync();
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
            await LoadAsync();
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
        await LoadAsync();
    }

    private async Task EmptyTrashAsync()
    {
        if (!await BottomSheet.ConfirmAsync(this, T("Empty Trash?"), T("Every note in the Trash is deleted for good. This cannot be undone."), T("Empty Trash")))
            return;
        var count = await _repo.EmptyTrashAsync();
        await LoadAsync();
        _ = Notice.ShowAsync(this, N(count, "1 note deleted for good", "{0} notes deleted for good"), above: Dock);
    }

    private async Task ImportMarkdownAsync()
    {
        try
        {
            if (await _docs.ImportMarkdownAsync() is not { } count)
                return;
            await LoadAsync();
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
        if (SearchRow.IsVisible)
        {
            _ = SetSearching(false);
            return true;
        }
        return base.OnBackButtonPressed();
    }
}
