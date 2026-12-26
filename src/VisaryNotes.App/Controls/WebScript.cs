using System.Text.Json;
using VisaryNotes.Core.Rendering;

namespace VisaryNotes.App.Controls;

/// <summary>Runs a page's functions. The answer comes back as it was given, without the escaping MAUI's own call leaves in.</summary>
public static class WebScript
{
    public static Task<string?> CallAsync(this WebView web, string function, params object?[] values) => RunAsync(web, PageMessages.Call(function, values));

    public static Task<string?> RunAsync(WebView web, string script)
    {
#if ANDROID
        if (web.Handler?.PlatformView is not global::Android.Webkit.WebView view)
            return Task.FromResult<string?>(null);
        var done = new TaskCompletionSource<string?>();
        view.EvaluateJavascript(script, new Answer(done));
        return done.Task;
    }

    private sealed class Answer(TaskCompletionSource<string?> done) : Java.Lang.Object, global::Android.Webkit.IValueCallback
    {
        public void OnReceiveValue(Java.Lang.Object? value)
        {
            var raw = value?.ToString();
            string? text = null;
            try
            {
                if (raw is not (null or "null" or ""))
                {
                    using var json = JsonDocument.Parse(raw);
                    text = json.RootElement.ValueKind == JsonValueKind.String ? json.RootElement.GetString() : json.RootElement.GetRawText();
                }
            }
            catch (JsonException)
            {
            }
            done.TrySetResult(text);
        }
#else
        return web.EvaluateJavaScriptAsync(script);
#endif
    }
}
