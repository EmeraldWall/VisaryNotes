using VisaryNotes.Core.Data;
using VisaryNotes.Core.Rendering;

namespace VisaryNotes.App.Controls;

/// <summary>
/// The one view for showing a note as it reads, used by the editor's read view and the reader's notes sheet,
/// so both handle links the same way: web and mail links open outside the app, a quote's source link opens the
/// document at the passage, and ticked task boxes are reported. Only the app's own page may load inside it.
/// </summary>
public static class NoteWebView
{
    /// <param name="onTask">Called with a ticked box's position among the note's tasks.</param>
    /// <param name="onDocument">Called with a quote's document and highlight; by default the document opens in the reader.</param>
    public static WebView Create(Func<int, Task>? onTask = null, Func<int, int, Task>? onDocument = null)
    {
        var web = new WebView();
        web.SetDynamicResource(VisualElement.BackgroundColorProperty, "Paper");
        web.Navigating += async (_, e) =>
        {
            if (IsOwnPage(e.Url))
                return;
            e.Cancel = true;
            if (PageMessages.Parse(e.Url) is { } messages)
            {
                foreach (var m in messages)
                    if (m.Kind == "task" && onTask is not null)
                        await onTask(m.Int("i"));
            }
            else if (DocumentLink.TryParse(e.Url, out var document, out var highlight))
            {
                await (onDocument ?? ((d, h) => Shell.Current.GoToAsync($"reader?doc={d}&hl={h}")))(document, highlight);
            }
            else
            {
                await OpenOutsideAsync(e.Url);
            }
        };
        return web;
    }

    /// <summary>
    /// Android may report the page the app has just handed over as about:blank. Cancelling that would stop the page
    /// halfway, and leave it empty.
    /// </summary>
    public static bool IsOwnPage(string url) =>
        url.StartsWith("about:blank", StringComparison.Ordinal) ||
        url.StartsWith("file:///android_asset/", StringComparison.Ordinal) || url.StartsWith("data:text/html", StringComparison.Ordinal);

    /// <summary>Links open in the browser, the mail app or the dialler, never inside the app.</summary>
    public static async Task OpenOutsideAsync(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var link) || link.Scheme is not ("http" or "https" or "mailto" or "tel"))
            return;
        try
        {
            await Launcher.Default.OpenAsync(link);
        }
        catch (Exception)
        {
            // No app on the phone opens this kind of link.
        }
    }
}
