using System.Collections.ObjectModel;
using System.ComponentModel;
using VisaryNotes.App.Controls;
using VisaryNotes.App.Services;
using VisaryNotes.Core.Data;
using VisaryNotes.Core.Documents;
using VisaryNotes.Core.Theming;
using static VisaryNotes.Core.Localization.L;

namespace VisaryNotes.App.Pages;

/// <summary>A page in the new order. Its picture comes when it scrolls into view.</summary>
public sealed class PageTile(PdfPagePick pick) : INotifyPropertyChanged
{
    public PdfPagePick Pick { get; } = pick;
    public event PropertyChangedEventHandler? PropertyChanged;

    public double Turn => Pick.Turn;
    public int Number { get; set => Set(ref field, value); }
    public bool IsChosen { get; set => Set(ref field, value); }
    public ImageSource? Picture { get; set => Set(ref field, value); }

    public Color Edge => ThemeService.Res(IsChosen ? "Accent" : "Hair");
    public Color Back => ThemeService.Res(IsChosen ? "Fill" : "Base");
    public double EdgeWidth => IsChosen ? 3 : 1;
    /// <summary>A thicker edge takes its room from the space inside, so nothing moves when a page is chosen.</summary>
    public Thickness Inside => ThemeCatalog.Token("space", "sp-2") + 1 - EdgeWidth;
    public string Box => IsChosen ? Icons.BoxOn : Icons.BoxOff;
    public Color BoxInk => ThemeService.Res(IsChosen ? "Accent" : "Soft");
    public string Spoken => IsChosen ? T("Page {0}, selected", Number) : T("Page {0}", Number);

    private void Set<TValue>(ref TValue field, TValue value)
    {
        if (EqualityComparer<TValue>.Default.Equals(field, value))
            return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }
}

/// <summary>
/// The pages of a PDF side by side, to turn, move, remove and take out, and to join several files into one.
/// Route: pages?docs=1,2. One document is saved as an edited copy, several as a new file.
/// </summary>
public sealed class PagesPage : ContentPage, IQueryAttributable
{
    private readonly LibraryRepository _repo;
    private readonly DocumentService _docs;
    private readonly PageBar _top = new();
    private readonly CommandBar _commands = new();
    private readonly CollectionView _list;
    private readonly List<DocumentEntry> _entries = [];
    private readonly List<byte[]> _files = [];
#if ANDROID
    private readonly List<Platforms.Android.PdfPages> _drawers = [];
#endif
    /// <summary>The order after every step, the last of which shows.</summary>
    private readonly List<IReadOnlyList<PdfPagePick>> _steps = [];
    private ObservableCollection<PageTile> _tiles = [];
    private bool _busy;

    public PagesPage(LibraryRepository repo, DocumentService docs)
    {
        _repo = repo;
        _docs = docs;
        _top.Leaving = Leave;
        _list = new CollectionView
        {
            ItemsLayout = new GridItemsLayout(3, ItemsLayoutOrientation.Vertical),
            ItemTemplate = new DataTemplate(MakeTile),
            ItemSizingStrategy = ItemSizingStrategy.MeasureFirstItem,
            Margin = new Thickness(ThemeCatalog.Token("space", "sp-2"), 0)
        };
        SizeChanged += (_, _) => ((GridItemsLayout)_list.ItemsLayout).Span = Math.Max(2, (int)(Width / 124));
        var root = new Grid { RowDefinitions = [new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto)] };
        root.Add(_top, 0, 0);
        root.Add(_list, 0, 1);
        root.Add(_commands, 0, 2);
        Content = root;
    }

    public async void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (_files.Count > 0 || !query.TryGetValue("docs", out var ids))
            return;
        try
        {
            foreach (var id in Uri.UnescapeDataString(ids.ToString()!).Split(',').Select(int.Parse))
                if (await _repo.GetDocumentAsync(id) is { } entry && File.Exists(entry.Uri))
                    await AddAsync(entry);
        }
        catch (Exception ex)
        {
            await BottomSheet.AlertAsync(this, T("This file cannot be changed"), DocumentService.Reason(ex));
            await Go.BackAsync(this);
            return;
        }
        // Where it starts from is not a change.
        if (_steps.Count > 1)
            _steps.RemoveRange(0, _steps.Count - 1);
        Show();
    }

    private async Task AddAsync(DocumentEntry entry)
    {
        var bytes = await File.ReadAllBytesAsync(entry.Uri);
        var count = await Task.Run(() => PdfOrganizer.PagesOf(bytes));
#if ANDROID
        _drawers.Add(await Task.Run(() => new Platforms.Android.PdfPages(entry.Uri, null, 260)));
#endif
        _files.Add(bytes);
        _entries.Add(entry);
        var file = _files.Count - 1;
        _steps.Add([.. _steps.LastOrDefault() ?? [], .. Enumerable.Range(1, count).Select(n => new PdfPagePick(file, n))]);
    }

    private View MakeTile()
    {
        var picture = new Image { Aspect = Aspect.AspectFit, InputTransparent = true };
        picture.SetBinding(Image.SourceProperty, static (PageTile t) => t.Picture);
        picture.SetBinding(RotationProperty, static (PageTile t) => t.Turn);
        var number = new Label { Style = (Style)Application.Current!.Resources["Small"], VerticalOptions = LayoutOptions.Center };
        number.SetBinding(Label.TextProperty, static (PageTile t) => t.Number);
        var box = new Label { Style = (Style)Application.Current.Resources["Icon24"] };
        box.SetBinding(Label.TextProperty, static (PageTile t) => t.Box);
        box.SetBinding(Label.TextColorProperty, static (PageTile t) => t.BoxInk);
        var line = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto)] };
        line.Add(number, 0);
        line.Add(box, 1);
        // Square, so that a page that lies on its side has the same room.
        var body = new Grid { RowDefinitions = [new(new GridLength(104)), new(GridLength.Auto)], RowSpacing = ThemeCatalog.Token("space", "sp-1") };
        body.Add(picture, 0, 0);
        body.Add(line, 0, 1);
        var tile = new Border { StrokeShape = Pressable.Corner, Margin = ThemeCatalog.Token("space", "sp-1"), Content = body };
        tile.SetBinding(Border.StrokeProperty, static (PageTile t) => t.Edge, converter: Brushes);
        tile.SetBinding(Border.PaddingProperty, static (PageTile t) => t.Inside);
        tile.SetBinding(Border.StrokeThicknessProperty, static (PageTile t) => t.EdgeWidth);
        tile.SetBinding(BackgroundColorProperty, static (PageTile t) => t.Back);
        tile.SetBinding(SemanticProperties.DescriptionProperty, static (PageTile t) => t.Spoken);
        tile.GestureRecognizers.Add(new TapGestureRecognizer
        {
            Command = new Command(() =>
            {
                if (tile.BindingContext is not PageTile page)
                    return;
                page.IsChosen = !page.IsChosen;
                ShowCommands();
            })
        });
        tile.BindingContextChanged += async (_, _) =>
        {
            if (tile.BindingContext is PageTile { Picture: null } page)
                page.Picture = await DrawAsync(page.Pick);
        };
        return tile;
    }

    private static readonly IValueConverter Brushes = new ToBrush();

    private sealed class ToBrush : IValueConverter
    {
        public object? Convert(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) => new SolidColorBrush((Color)value!);
        public object? ConvertBack(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) => throw new NotSupportedException();
    }

    private async Task<ImageSource?> DrawAsync(PdfPagePick pick)
    {
#if ANDROID
        try
        {
            if (pick.File < _drawers.Count && await _drawers[pick.File].DrawAsync(pick.Page, CancellationToken.None) is { } address)
                return ImageSource.FromFile(new Uri(address).LocalPath);
        }
        catch (Exception ex) when (ex is ObjectDisposedException or Java.Lang.Throwable)
        {
            // The page was left while it was being drawn.
        }
#endif
        return await Task.FromResult<ImageSource?>(null);
    }

    private List<PageTile> Chosen => _tiles.Where(t => t.IsChosen).ToList();

    /// <summary>Shows the last step. Pages that stay chosen are the ones just worked on, so that turning twice is two taps.</summary>
    private void Show(IReadOnlyCollection<PdfPagePick>? chosen = null)
    {
        var known = _tiles.GroupBy(t => (t.Pick.File, t.Pick.Page)).ToDictionary(g => g.Key, g => g.First().Picture);
        _tiles = new ObservableCollection<PageTile>(_steps[^1].Select((p, i) => new PageTile(p)
        {
            Number = i + 1,
            IsChosen = chosen?.Contains(p) == true,
            Picture = known.GetValueOrDefault((p.File, p.Page))
        }));
        _list.ItemsSource = _tiles;
        ShowCommands();
    }

    private void ShowCommands()
    {
        var chosen = Chosen.Count;
        _top.Title = _files.Count > 1 ? T("Join files") : T("Arrange pages");
        _top.Caption = chosen > 0 ? N(chosen, "1 selected", "{0} selected") : N(_tiles.Count, "1 page", "{0} pages");
        var undo = Pressable.Quiet(Icons.Make(Icons.Undo), T("Undo"), Undo);
        undo.Opacity = _steps.Count > 1 ? 1 : 0.4;
        var save = new Pressable(SaveAsync)
        {
            HeightRequest = ThemeCatalog.Token("size", "h-control"),
            Padding = (Thickness)Application.Current!.Resources["InsetButtonSmall"],
            Opacity = CanSave ? 1 : 0.4,
            Content = new Label { Text = T("Save"), Style = (Style)Application.Current.Resources["LinkText"] }
        };
        SemanticProperties.SetDescription(save, T("Save"));
        _top.Trailing = new HorizontalStackLayout { Children = { undo, save } };
        if (chosen == 0)
            _commands.SetActions(new BarAction(Icons.AddFile, T("Add a PDF"), AddFileAsync), new BarAction(Icons.Select, T("Select all"), () =>
            {
                foreach (var t in _tiles)
                    t.IsChosen = true;
                ShowCommands();
                return Task.CompletedTask;
            }));
        else
            _commands.SetActions(new BarAction(Icons.Turn, T("Turn"), TurnAsync), new BarAction(Icons.Move, T("Move"), MoveAsync),
                new BarAction(Icons.Copy, T("Extract"), TakeOutAsync), new BarAction(Icons.Delete, T("Delete"), DeleteAsync));
    }

    private bool CanSave => _steps.Count > 1 || _files.Count > 1;

    private void Step(IEnumerable<PdfPagePick> pages, IReadOnlyCollection<PdfPagePick>? chosen = null)
    {
        _steps.Add(pages.ToList());
        Show(chosen);
    }

    private void Undo()
    {
        if (_steps.Count < 2)
            return;
        _steps.RemoveAt(_steps.Count - 1);
        Show();
    }

    private Task TurnAsync()
    {
        var turned = _tiles.Select(t => (t.IsChosen, Pick: t.IsChosen ? t.Pick with { Turn = (t.Pick.Turn + 90) % 360 } : t.Pick)).ToList();
        Step(turned.Select(t => t.Pick), turned.Where(t => t.IsChosen).Select(t => t.Pick).ToList());
        return Task.CompletedTask;
    }

    private async Task MoveAsync()
    {
        var chosen = Chosen.Select(t => t.Pick).ToList();
        var typed = await BottomSheet.PromptAsync(this, N(chosen.Count, "Move 1 page", "Move {0} pages"), "", T("Move"), T("1 to {0}", _tiles.Count),
            chosen.Count == 1 ? T("Which page number should it have?") : T("Which page number should the first of them have?"), keyboard: Keyboard.Numeric);
        if (!int.TryParse(typed, out var place))
            return;
        var rest = _tiles.Where(t => !t.IsChosen).Select(t => t.Pick).ToList();
        rest.InsertRange(Math.Clamp(place - 1, 0, rest.Count), chosen);
        Step(rest, chosen);
    }

    private async Task DeleteAsync()
    {
        if (Chosen.Count == _tiles.Count)
        {
            await BottomSheet.AlertAsync(this, T("One page has to stay"), T("A PDF cannot be empty. To remove the whole file, use Remove from Library."));
            return;
        }
        Step(_tiles.Where(t => !t.IsChosen).Select(t => t.Pick));
    }

    /// <summary>Puts copies of the chosen pages into a file of their own. This document stays as it is.</summary>
    private Task TakeOutAsync() => WorkAsync(async () =>
    {
        var pages = Chosen.Select(t => t.Pick).ToList();
        var bytes = await Task.Run(() => PdfOrganizer.Build(_files, pages));
        var made = await _docs.AddMadeAsync(T("{0} (pages)", Stem(_entries[pages[0].File])) + ".pdf", bytes, DocumentKind.Pdf);
        foreach (var t in _tiles)
            t.IsChosen = false;
        ShowCommands();
        _ = Notice.ShowAsync(this, T("Saved as {0}", made.DisplayName), T("Share"), () => DocumentService.ShareAsync(made), _commands);
    });

    private Task AddFileAsync() => WorkAsync(async () =>
    {
        if (await _docs.PickAsync(["application/pdf"]) is not { Count: > 0 } picked)
            return;
        var result = await _docs.ImportAsync(picked);
        foreach (var entry in result.Added.Where(a => a.Kind == DocumentKind.Pdf))
            await AddAsync(entry);
        Show();
        if (result.Failed.Count > 0)
            await BottomSheet.AlertAsync(this, N(result.Failed.Count, "This file could not be opened", "{0} files could not be opened"), string.Join("\n\n", result.Failed.Select(f => f.Reason)));
    });

    private Task SaveAsync() => !CanSave ? Task.CompletedTask : WorkAsync(async () =>
    {
        var pages = _steps[^1];
        var bytes = await Task.Run(() => PdfOrganizer.Build(_files, pages));
        var saved = _files.Count == 1
            ? await _docs.SaveEditedAsync(_entries[0], bytes)
            : await _docs.AddMadeAsync(T("{0} (joined)", Stem(_entries[0])) + ".pdf", bytes, DocumentKind.Pdf);
        await App.OpenMadeAsync(saved);
    });

    private static string Stem(DocumentEntry entry) => Path.GetFileNameWithoutExtension(entry.DisplayName);

    /// <summary>One piece of work at a time, with its errors said in words.</summary>
    private async Task WorkAsync(Func<Task> work)
    {
        if (_busy)
            return;
        _busy = true;
        try
        {
            await work();
        }
        catch (Exception ex)
        {
            await BottomSheet.AlertAsync(this, T("This did not work"), DocumentService.Reason(ex));
        }
        finally
        {
            _busy = false;
        }
    }

    private bool Leave()
    {
        if (!CanSave || _busy)
            return false;
        _ = BottomSheet.MenuAsync(this, T("Save your changes?"), null,
            new SheetOption(Icons.Save, T("Save"), SaveAsync),
            new SheetOption(Icons.Delete, T("Leave without saving"), () => Go.BackAsync(this)));
        return true;
    }

    protected override bool OnBackButtonPressed() => BottomSheet.Dismiss(this) || Leave() || base.OnBackButtonPressed();

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        Dispatcher.Dispatch(() =>
        {
            if (Shell.Current?.Navigation.NavigationStack.Contains(this) == true)
                return;
#if ANDROID
            _drawers.ForEach(d => d.Dispose());
            _drawers.Clear();
#endif
        });
    }
}
