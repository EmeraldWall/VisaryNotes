using System.Text.Json;
using VisaryNotes.App.Controls;
using VisaryNotes.App.Services;
using VisaryNotes.Core.Documents;
using VisaryNotes.Core.Theming;
using static VisaryNotes.Core.Localization.L;

namespace VisaryNotes.App.Pages;

/// <summary>
/// Makes a PDF of photos: of paper, which is cut out, pulled straight and made white, or of anything else.
/// Every photo and setting is kept in a folder until the PDF is saved, because a phone with little memory may end
/// this app while its camera is open.
/// </summary>
public sealed class ScanPage : ContentPage
{
    /// <summary>One photo with what was chosen for it.</summary>
    private sealed class Sheet
    {
        public required string Photo { get; init; }
        public double[] Corners { get; set; } = [];
        public int Turn { get; set; }
        public ScanLook Look { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        /// <summary>Goes up with every change, so that an old picture is never shown from a cache.</summary>
        public int Version { get; set; }
        /// <summary>Path of the finished page, made when it is first shown.</summary>
        public string Page => $"{Photo}.{Version}.page.jpg";
    }

    private static string Folder => Path.Combine(FileSystem.CacheDirectory, "scan");
    private static string List => Path.Combine(Folder, "scan.json");

    /// <summary>True when photos from a scan that was not saved are still there.</summary>
    public static bool HasUnfinished => Directory.Exists(Folder) && Photos().Any();

    private static IEnumerable<string> Photos() =>
        Directory.EnumerateFiles(Folder, "*.jpg").Where(f => !f.EndsWith(".page.jpg", StringComparison.Ordinal) && new FileInfo(f).Length > 0).Order();

    private readonly DocumentService _docs;
    private readonly PageBar _top = new();
    private readonly CommandBar _commands = new();
    private readonly Image _picture = new() { Aspect = Aspect.AspectFit };
    private readonly GraphicsView _handles = new() { IsVisible = false, BackgroundColor = Colors.Transparent };
    private readonly Pressable _previous, _next;
    private readonly Label _hint;
    private readonly Cropper _cropper;
    private List<Sheet> _sheets = [];
    private int _at;
    private bool _cropping, _busy, _started;

    public ScanPage(DocumentService docs)
    {
        _docs = docs;
        _cropper = new Cropper();
        _handles.Drawable = _cropper;
        _handles.StartInteraction += (_, e) => _cropper.Take(e.Touches[0]);
        _handles.DragInteraction += (_, e) =>
        {
            _cropper.Drag(e.Touches[0]);
            _handles.Invalidate();
        };
        SemanticProperties.SetDescription(_handles, T("Corners of the sheet"));
        _previous = Pressable.Quiet(Icons.Make(Icons.Previous), T("Previous page"), () => _ = GoAsync(_at - 1));
        _next = Pressable.Quiet(Icons.Make(Icons.Forward), T("Next page"), () => _ = GoAsync(_at + 1));
        (_previous.HorizontalOptions, _next.HorizontalOptions) = (LayoutOptions.Start, LayoutOptions.End);
        _hint = new Label { Style = (Style)Application.Current!.Resources["Note"], HorizontalTextAlignment = TextAlignment.Center, Margin = ThemeCatalog.Token("space", "sp-6"), VerticalOptions = LayoutOptions.Center };
        var root = new Grid { RowDefinitions = [new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto)] };
        root.SetDynamicResource(BackgroundColorProperty, "Desk");
        var middle = new Grid { Padding = ThemeCatalog.Token("space", "sp-4") };
        middle.Children.Add(_picture);
        middle.Children.Add(_handles);
        middle.Children.Add(_hint);
        root.Add(_top, 0, 0);
        root.Add(middle, 0, 1);
        root.Add(_commands, 0, 2);
        Content = root;
        _top.Leaving = Leave;
        _top.Title = T("Scan");
        Show();
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (_started)
            return;
        _started = true;
        await WorkAsync(async () =>
        {
            Directory.CreateDirectory(Folder);
            try
            {
                if (File.Exists(List))
                    _sheets = JsonSerializer.Deserialize<List<Sheet>>(await File.ReadAllTextAsync(List)) ?? [];
            }
            catch (JsonException)
            {
                // The photos are still there and are taken in again below.
            }
            _sheets.RemoveAll(s => !File.Exists(s.Photo));
            // A photo the camera saved while this app was gone.
            foreach (var photo in Photos().Except(_sheets.Select(s => s.Photo)).ToList())
                await AddAsync(photo);
            await GoAsync(_sheets.Count - 1, force: true);
        });
        if (_sheets.Count == 0)
            await AddPageAsync();
    }

    // The pages

    private async Task AddPageAsync()
    {
        await BottomSheet.MenuAsync(this, _sheets.Count == 0 ? T("Make a PDF from photos") : T("Add a page"), null,
            new SheetOption(Icons.Camera, T("Take a photo"), TakeAsync),
            new SheetOption(Icons.Pictures, T("Choose photos"), ChooseAsync));
        if (_sheets.Count == 0)
            Show();
    }

    private Task TakeAsync() => WorkAsync(async () =>
    {
#if ANDROID
        var photo = Path.Combine(Folder, $"{DateTime.UtcNow.Ticks}.jpg");
        if (!await Platforms.Android.PhoneFiles.PhotographAsync(photo))
            return;
        await AddAsync(photo);
        await GoAsync(_sheets.Count - 1, force: true);
#else
        await Task.CompletedTask;
#endif
    });

    private Task ChooseAsync() => WorkAsync(async () =>
    {
        var picked = await _docs.PickAsync(["image/*"]);
        var failed = 0;
        foreach (var file in picked)
        {
            var photo = Path.Combine(Folder, $"{DateTime.UtcNow.Ticks}.jpg");
            try
            {
                await using (var source = await file.Open())
                await using (var target = File.Create(photo))
                    await source.CopyToAsync(target);
                await AddAsync(photo);
            }
            catch (Exception)
            {
                failed++;
                File.Delete(photo);
            }
        }
        if (picked.Count > failed)
            await GoAsync(_sheets.Count - 1, force: true);
        if (failed > 0)
            await BottomSheet.AlertAsync(this, T("Some photos were left out"), N(failed, "1 photo could not be read.", "{0} photos could not be read."));
    });

    private async Task AddAsync(string photo)
    {
#if ANDROID
        var corners = await Task.Run(() =>
        {
            Platforms.Android.ScanImages.Import(photo, photo);
            return Platforms.Android.ScanImages.Corners(photo);
        });
        _sheets.Add(new Sheet { Photo = photo, Corners = corners.SelectMany(c => new[] { c.X, c.Y }).ToArray(), Look = _sheets.LastOrDefault()?.Look ?? ScanLook.Paper });
        Keep();
#else
        await Task.CompletedTask;
#endif
    }

    private void Keep() => File.WriteAllText(List, JsonSerializer.Serialize(_sheets));

    private async Task GoAsync(int at, bool force = false)
    {
        if (_sheets.Count == 0)
        {
            _at = 0;
            _picture.Source = null;
            Show();
            return;
        }
        at = Math.Clamp(at, 0, _sheets.Count - 1);
        if (at == _at && !force)
            return;
        _at = at;
        Show();
        await MakeAsync(_sheets[at]);
        if (_at == at && !_cropping)
            _picture.Source = ImageSource.FromFile(_sheets[at].Page);
    }

    private static async Task MakeAsync(Sheet sheet)
    {
        if (File.Exists(sheet.Page) && sheet.Width > 0)
            return;
#if ANDROID
        var c = sheet.Corners;
        (sheet.Width, sheet.Height) = await Task.Run(() => Platforms.Android.ScanImages.Make(sheet.Photo, sheet.Page,
            [(c[0], c[1]), (c[2], c[3]), (c[4], c[5]), (c[6], c[7])], sheet.Turn, sheet.Look));
#else
        await Task.CompletedTask;
#endif
    }

    private Task ChangeAsync(Action<Sheet> change) => WorkAsync(async () =>
    {
        var sheet = _sheets[_at];
        File.Delete(sheet.Page);
        change(sheet);
        sheet.Version++;
        Keep();
        await GoAsync(_at, force: true);
    });

    // What shows

    private void Show()
    {
        var any = _sheets.Count > 0;
        _top.Caption = any ? T("Page {0} of {1}", _at + 1, _sheets.Count) : "";
        _hint.Text = any ? "" : T("Take photos of paper, or choose pictures. They become the pages of one PDF.");
        _previous.Opacity = _at > 0 ? 1 : 0.4;
        _next.Opacity = _at < _sheets.Count - 1 ? 1 : 0.4;
        var save = new Pressable(SaveAsync)
        {
            HeightRequest = ThemeCatalog.Token("size", "h-control"),
            Padding = (Thickness)Application.Current!.Resources["InsetButtonSmall"],
            Content = new Label { Text = T("Save"), Style = (Style)Application.Current.Resources["LinkText"] }
        };
        SemanticProperties.SetDescription(save, T("Save"));
        var trailing = new HorizontalStackLayout();
        if (_sheets.Count > 1)
        {
            trailing.Add(_previous);
            trailing.Add(_next);
        }
        trailing.Add(save);
        _top.Trailing = any && !_cropping ? trailing : null;

        var add = new BarAction(Icons.Plus, T("Add a page"), AddPageAsync, IsPrimary: true);
        if (_cropping)
            _commands.SetActions(new BarAction(Icons.Check, T("Done"), FinishCropAsync, IsPrimary: true));
        else if (!any)
            _commands.SetActions(add);
        else
            _commands.SetActions(new BarAction(Icons.Crop, T("Crop"), CropAsync), new BarAction(Icons.Look, T("Look"), LookAsync), add,
                new BarAction(Icons.Turn, T("Turn"), () => ChangeAsync(s => s.Turn = (s.Turn + 90) % 360)), new BarAction(Icons.Delete, T("Delete"), DeleteAsync));
    }

    private Task CropAsync() => WorkAsync(async () =>
    {
        var sheet = _sheets[_at];
        var (width, height) = await Task.Run(() => SizeOf(sheet.Photo));
        _cropper.Start(sheet.Corners, width, height);
        _cropping = true;
        _picture.Source = ImageSource.FromFile(sheet.Photo);
        _handles.IsVisible = true;
        _handles.Invalidate();
        Show();
    });

    private static (double, double) SizeOf(string photo)
    {
#if ANDROID
        using var options = new global::Android.Graphics.BitmapFactory.Options { InJustDecodeBounds = true };
        global::Android.Graphics.BitmapFactory.DecodeFile(photo, options);
        return (options.OutWidth, options.OutHeight);
#else
        return (1, 1);
#endif
    }

    private Task FinishCropAsync()
    {
        StopCropping();
        return ChangeAsync(s => s.Corners = _cropper.Corners);
    }

    private void StopCropping()
    {
        _cropping = false;
        _handles.IsVisible = false;
        _picture.Source = null;
    }

    private Task LookAsync() => BottomSheet.MenuAsync(this, T("Look of the page"), null,
        new SheetOption(Icons.Licence, T("Black and white"), () => ChangeAsync(s => s.Look = ScanLook.Paper)),
        new SheetOption(Icons.Theme, T("White paper, colours kept"), () => ChangeAsync(s => s.Look = ScanLook.Colour)),
        new SheetOption(Icons.Pictures, T("As photographed"), () => ChangeAsync(s => s.Look = ScanLook.Photo)));

    private Task DeleteAsync() => WorkAsync(async () =>
    {
        var sheet = _sheets[_at];
        _sheets.RemoveAt(_at);
        File.Delete(sheet.Photo);
        File.Delete(sheet.Page);
        Keep();
        await GoAsync(Math.Min(_at, _sheets.Count - 1), force: true);
    });

    // Saving and leaving

    private async Task SaveAsync()
    {
        if (_busy || _sheets.Count == 0)
            return;
        var name = await BottomSheet.PromptAsync(this, T("Save as PDF"), T("Scan {0}", DateTime.Now.ToString("d MMM yyyy", Culture)), T("Save"), T("Name in your Library"));
        if (name is null)
            return;
        await WorkAsync(async () =>
        {
            async Task<byte[]> Build()
            {
                foreach (var sheet in _sheets)
                    await MakeAsync(sheet);
                return PdfOrganizer.FromPhotos(_sheets.Select(s => new PhotoPage(File.ReadAllBytes(s.Page), s.Width, s.Height)));
            }
            var saved = await _docs.AddMadeAsync(name + ".pdf", await Task.Run(Build), DocumentKind.Pdf);
            Directory.Delete(Folder, true);
            _sheets = [];
            await App.OpenMadeAsync(saved);
        });
    }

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
        if (_cropping)
        {
            StopCropping();
            _ = GoAsync(_at, force: true);
            return true;
        }
        if (_sheets.Count == 0)
            return false;
        _ = BottomSheet.MenuAsync(this, T("Save this scan?"), null,
            new SheetOption(Icons.Save, T("Save as PDF"), SaveAsync),
            new SheetOption(Icons.Delete, T("Delete these photos"), async () =>
            {
                Directory.Delete(Folder, true);
                _sheets = [];
                await Go.BackAsync(this);
            }));
        return true;
    }

    protected override bool OnBackButtonPressed() => BottomSheet.Dismiss(this) || Leave() || base.OnBackButtonPressed();

    /// <summary>The four corners over the photo. Each is moved by a drag that starts nearest to it.</summary>
    private sealed class Cropper : IDrawable
    {
        private double _aspect = 1;
        private RectF _box;
        private int _held = -1;
        private PointF _from, _was;

        public double[] Corners { get; private set; } = [0, 0, 1, 0, 1, 1, 0, 1];

        public void Start(double[] corners, double width, double height)
        {
            Corners = [.. corners];
            _aspect = width / Math.Max(1, height);
        }

        private PointF At(int i) => new((float)(_box.Left + Corners[i * 2] * _box.Width), (float)(_box.Top + Corners[i * 2 + 1] * _box.Height));

        public void Take(PointF p)
        {
            _held = Enumerable.Range(0, 4).MinBy(i => At(i).Distance(p));
            (_from, _was) = (p, At(_held));
        }

        /// <summary>The corner moves as far as the finger did, so the finger need not cover it.</summary>
        public void Drag(PointF p)
        {
            if (_held < 0 || _box.Width <= 0)
                return;
            Corners[_held * 2] = Math.Clamp((_was.X + p.X - _from.X - _box.Left) / _box.Width, 0, 1);
            Corners[_held * 2 + 1] = Math.Clamp((_was.Y + p.Y - _from.Y - _box.Top) / _box.Height, 0, 1);
        }

        public void Draw(ICanvas canvas, RectF area)
        {
            // Where the photo lies: as large as fits, in the middle, as the picture below does it.
            var width = Math.Min(area.Width, area.Height * _aspect);
            var height = width / _aspect;
            _box = new RectF((float)((area.Width - width) / 2), (float)((area.Height - height) / 2), (float)width, (float)height);
            var shape = new PathF(At(0));
            for (var i = 1; i < 4; i++)
                shape.LineTo(At(i));
            shape.Close();
            canvas.StrokeColor = Colors.White;
            canvas.StrokeSize = 5;
            canvas.DrawPath(shape);
            canvas.StrokeColor = Color.FromArgb("#0B6B4F");
            canvas.StrokeSize = 2.5f;
            canvas.DrawPath(shape);
            for (var i = 0; i < 4; i++)
            {
                canvas.FillColor = Colors.White;
                canvas.FillCircle(At(i), 12);
                canvas.FillColor = Color.FromArgb("#0B6B4F");
                canvas.FillCircle(At(i), 9);
            }
        }
    }
}
