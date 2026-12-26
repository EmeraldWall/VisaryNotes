using Android.Webkit;
using Microsoft.Maui.Handlers;
using Microsoft.Maui.Platform;
using VisaryNotes.App.Controls;

namespace VisaryNotes.App.Platforms.Android.Handlers;

/// <summary>Replaces a web view whose process Android ended, so the app goes on (Controls/WebRestart.cs).</summary>
public static class WebProcess
{
    public static void Register() =>
        WebViewHandler.Mapper.AppendToMapping(nameof(WebViewClient), (handler, _) =>
        {
            if (handler is WebViewHandler web)
                web.PlatformView.SetWebViewClient(new Client(web));
        });

    private sealed class Client(WebViewHandler handler) : MauiWebViewClient(handler)
    {
        private readonly WeakReference<WebViewHandler> _handler = new(handler);

        public override bool OnRenderProcessGone(global::Android.Webkit.WebView? view, RenderProcessGoneDetail? detail)
        {
            if (_handler.TryGetTarget(out var h) && h.VirtualView is Microsoft.Maui.Controls.WebView web)
                web.Dispatcher.Dispatch(() => WebRestart.Replace(web));
            return true;
        }
    }
}
