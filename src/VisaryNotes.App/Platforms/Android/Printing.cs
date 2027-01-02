using Android.Content;
using Android.OS;
using Android.Print;
using Android.Webkit;
using Java.Lang;
using File = System.IO.File;
using WebView = Android.Webkit.WebView;

namespace VisaryNotes.App.Platforms.Android;

/// <summary>Android's own print page, which also saves as PDF. It finds printers by itself; the app stays offline.</summary>
public static class Printing
{
    /// <summary>The page being printed. Android asks it for more as long as the print page is open.</summary>
    private static WebView? _page;

    public static void Pdf(string path, string name, int pages) => Start(name, new PdfAdapter(path, name, pages), sideways: false);

    public static void Html(string html, string name, bool sideways)
    {
        if (Platform.CurrentActivity is not { } activity)
            return;
        _page?.Destroy();
        _page = new WebView(activity);
        _page.SetWebViewClient(new Ready(() => Start(name, _page!.CreatePrintDocumentAdapter(name), sideways)));
        _page.LoadDataWithBaseURL("file:///android_asset/", html, "text/html", "utf-8", null);
    }

    private static void Start(string name, PrintDocumentAdapter adapter, bool sideways)
    {
        if (Platform.CurrentActivity?.GetSystemService(Context.PrintService) is not PrintManager manager)
            return;
        var paper = PrintAttributes.MediaSize.IsoA4!;
        manager.Print(name, adapter, new PrintAttributes.Builder().SetMediaSize(sideways ? paper.AsLandscape() : paper)!.Build());
    }

    private sealed class Ready(Action run) : WebViewClient
    {
        private bool _done;

        public override void OnPageFinished(WebView? view, string? url)
        {
            if (_done)
                return;
            _done = true;
            run();
        }
    }

    /// <summary>A PDF goes to the printer as it is.</summary>
    private sealed class PdfAdapter(string path, string name, int pages) : PrintDocumentAdapter
    {
        public override void OnLayout(PrintAttributes? oldAttributes, PrintAttributes? newAttributes, CancellationSignal? cancel, LayoutResultCallback? callback, Bundle? extras)
        {
            if (cancel?.IsCanceled == true)
                callback?.OnLayoutCancelled();
            else
                callback?.OnLayoutFinished(new PrintDocumentInfo.Builder(name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) ? name : name + ".pdf")
                    .SetContentType(PrintContentType.Document)!.SetPageCount(pages)!.Build(), oldAttributes is null);
        }

        public override void OnWrite(PageRange[]? wanted, ParcelFileDescriptor? destination, CancellationSignal? cancel, WriteResultCallback? callback)
        {
            _ = Task.Run(() =>
            {
                try
                {
                    using (var source = File.OpenRead(path))
                    using (var target = new ParcelFileDescriptor.AutoCloseOutputStream(destination))
                    {
                        var part = new byte[81920];
                        for (int n; cancel?.IsCanceled != true && (n = source.Read(part)) > 0;)
                            target.Write(part, 0, n);
                    }
                    MainThread.BeginInvokeOnMainThread(() =>
                    {
                        if (cancel?.IsCanceled == true)
                            callback?.OnWriteCancelled();
                        else
                            callback?.OnWriteFinished([PageRange.AllPages!]);
                    });
                }
                catch (System.Exception ex) when (ex is System.IO.IOException or Throwable)
                {
                    MainThread.BeginInvokeOnMainThread(() => callback?.OnWriteFailed((string?)null));
                }
            });
        }
    }
}
