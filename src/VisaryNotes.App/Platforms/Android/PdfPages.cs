using Android.App;
using Android.Content;
using Android.Graphics;
using Android.Graphics.Pdf;
using Android.OS;
using Android.OS.Ext;
using Directory = System.IO.Directory;
using File = System.IO.File;
using Path = System.IO.Path;

namespace VisaryNotes.App.Platforms.Android;

/// <summary>
/// Draws the pages of one PDF with Android's own renderer, which shows them exactly as made. A page is drawn when the
/// reader comes near it, one at a time, so a file of any length opens at once and takes little memory. Drawn pages
/// are kept as pictures in the cache, so going back to one is immediate.
/// </summary>
public sealed class PdfPages : IDisposable
{
    /// <summary>Longest edge of a drawn page.</summary>
    private const int MaxEdge = 3400;
    private const long MaxCacheBytes = 120L * 1024 * 1024;

    private readonly SemaphoreSlim _one = new(1);
    private readonly ParcelFileDescriptor _file;
    /// <summary>Java objects are closed by name: disposing one in .NET only lets go of it, and leaves its page or file open.</summary>
    private readonly Action _closeRenderer;
    private readonly Func<int, (int Width, int Height, Action<Bitmap> Draw, Action Close)> _open;
    private readonly string _folder;
    private readonly bool _private;
    private readonly int _width;
    private bool _closed;

    private static string Root => Path.Combine(FileSystem.CacheDirectory, "pdf");

    /// <summary>
    /// True when this phone can draw pages of a PDF with a password: Android 15, or 12 to 14 with the system updates
    /// that most phones have received through Google Play.
    /// </summary>
    public static bool CanDrawLocked =>
        OperatingSystem.IsAndroidVersionAtLeast(35) || SdkExtensions.GetExtensionVersion((int)BuildVersionCodes.S) >= 13;

    /// <param name="width">How wide pages are drawn. Left out, wide enough to read and zoom.</param>
    public PdfPages(string path, string? password, int? width = null)
    {
        _private = password is not null;
        // Pages of a protected file are not left behind in the cache.
        _folder = Path.Combine(Root, (_private ? "private-" : "") + Path.GetFileNameWithoutExtension(path));
        _width = width ?? PageWidth();
        _file = ParcelFileDescriptor.Open(new Java.IO.File(path), ParcelFileMode.ReadOnly)!;
        try
        {
            if (password is null)
            {
                var r = new PdfRenderer(_file);
                (_closeRenderer, _open) = (r.Close, n => Open(r, n));
            }
            else
            {
                var load = new LoadParams.Builder().SetPassword(password).Build();
                if (OperatingSystem.IsAndroidVersionAtLeast(35))
                {
                    var r = new PdfRenderer(_file, load);
                    (_closeRenderer, _open) = (r.Close, n => Open(r, n));
                }
                else
                {
                    var r = new PdfRendererPreV(_file, load);
                    (_closeRenderer, _open) = (r.Close, n => Open(r, n));
                }
            }
        }
        catch
        {
            _file.Close();
            throw;
        }
        Trim(Path.GetFileName(_folder));
        Directory.CreateDirectory(_folder);
        Directory.SetLastWriteTimeUtc(_folder, DateTime.UtcNow);
    }

    private static (int, int, Action<Bitmap>, Action) Open(PdfRenderer renderer, int n)
    {
        var page = renderer.OpenPage(n)!;
        return (page.Width, page.Height, b => page.Render(b, null, null, PdfRenderMode.ForDisplay), page.Close);
    }

    private static (int, int, Action<Bitmap>, Action) Open(PdfRendererPreV renderer, int n)
    {
        var page = renderer.OpenPage(n)!;
        var how = new RenderParams.Builder((int)RenderParamsRenderMode.ForDisplay).Build();
        return (page.Width, page.Height, b => page.Render(b, null, null, how), page.Close);
    }

    /// <summary>Wider than the screen so a page stays sharp when zoomed, by less on phones with little memory.</summary>
    private static int PageWidth()
    {
        var screen = DeviceDisplay.Current.MainDisplayInfo;
        var memory = new ActivityManager.MemoryInfo();
        ((ActivityManager)global::Android.App.Application.Context.GetSystemService(Context.ActivityService)!).GetMemoryInfo(memory);
        var zoom = memory.TotalMem > 5L * 1024 * 1024 * 1024 ? 2.0 : 1.5;
        return (int)Math.Clamp(Math.Min(screen.Width, screen.Height) * zoom, 720, 2400);
    }

    /// <summary>Draws a page, counted from 1, and returns the address of its picture. Null when the page cannot be drawn.</summary>
    public async Task<string?> DrawAsync(int number, CancellationToken cancel)
    {
        var file = Path.Combine(_folder, $"{number}-{_width}.jpg");
        if (File.Exists(file))
            return Address(file);
        await _one.WaitAsync(cancel);
        try
        {
            if (_closed)
                return null;
            return await Task.Run(() => Draw(number, file), cancel) ? Address(file) : null;
        }
        finally
        {
            _one.Release();
        }
    }

    private static string Address(string file) => new Uri(file).AbsoluteUri;

    private bool Draw(int number, string file)
    {
        try
        {
            var (pageWidth, pageHeight, draw, close) = _open(number - 1);
            try
            {
                var w = _width;
                var h = (int)Math.Round(pageHeight * (double)w / Math.Max(1, pageWidth));
                if (h > MaxEdge)
                    (w, h) = ((int)Math.Round((double)w * MaxEdge / h), MaxEdge);
                using var bitmap = Bitmap.CreateBitmap(Math.Max(1, w), Math.Max(1, h), Bitmap.Config.Argb8888!)!;
                try
                {
                    // PDF pages are clear where nothing is drawn; paper is white.
                    bitmap.EraseColor(global::Android.Graphics.Color.White);
                    draw(bitmap);
                    using var stream = File.Create(file + ".tmp");
                    bitmap.Compress(Bitmap.CompressFormat.Jpeg!, 85, stream);
                }
                finally
                {
                    // A page takes 10 to 25 MB, so it is given back at once and not when the collector gets to it.
                    bitmap.Recycle();
                }
            }
            finally
            {
                // Android draws one page at a time and refuses the next one until this one is closed.
                close();
            }
            File.Move(file + ".tmp", file, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is Java.Lang.Throwable or IOException or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>Drops the pages of the files read longest ago, and whatever an interrupted run left of protected ones.</summary>
    private static void Trim(string keep)
    {
        try
        {
            if (!Directory.Exists(Root))
                return;
            long total = 0;
            foreach (var d in new DirectoryInfo(Root).GetDirectories().Where(d => d.Name != keep).OrderByDescending(d => d.LastWriteTimeUtc))
            {
                total += d.EnumerateFiles().Sum(f => f.Length);
                if (total > MaxCacheBytes || d.Name.StartsWith("private-", StringComparison.Ordinal))
                    d.Delete(true);
            }
        }
        catch (IOException)
        {
        }
    }

    public void Dispose()
    {
        // Waits for a page being drawn: closing the renderer under it would crash the app in native code.
        _ = Task.Run(async () =>
        {
            await _one.WaitAsync();
            _closed = true;
            _closeRenderer();
            _file.Close();
            if (_private && Directory.Exists(_folder))
                Directory.Delete(_folder, true);
            _one.Release();
        });
    }
}
