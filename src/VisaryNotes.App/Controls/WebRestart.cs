namespace VisaryNotes.App.Controls;

/// <summary>
/// Android draws web pages in a process of their own and ends it when memory runs short, which on an older phone is
/// an ordinary event. The view is dead after that and, unless the app replaces it, Android ends the app as well.
/// </summary>
public static class WebRestart
{
    private const int MostInAMinute = 2;

    private static readonly BindableProperty RestartsProperty = BindableProperty.CreateAttached("Restarts", typeof(List<long>), typeof(WebRestart), null);

    /// <summary>Raised when a view was replaced. The new one has loaded its page again from the start.</summary>
    public static event Action<WebView>? Restarted;

    /// <summary>Raised instead when a page ends its process again and again, so it is too much for this phone.</summary>
    public static event Action<WebView>? GaveUp;

    public static void Replace(WebView web)
    {
        var now = Environment.TickCount64;
        if (web.GetValue(RestartsProperty) is not List<long> restarts)
            web.SetValue(RestartsProperty, restarts = []);
        restarts.RemoveAll(at => now - at > 60_000);
        restarts.Add(now);
        var again = restarts.Count <= MostInAMinute;

        // Taking the view out and dropping its handler makes MAUI build a new one when it is put back.
        switch (web.Parent)
        {
            case Layout layout:
                var at = layout.IndexOf(web);
                layout.RemoveAt(at);
                web.Handler?.DisconnectHandler();
                web.Handler = null;
                if (again)
                    layout.Insert(at, web);
                break;
            case ContentView host:
                host.Content = null;
                web.Handler?.DisconnectHandler();
                web.Handler = null;
                if (again)
                    host.Content = web;
                break;
        }
        (again ? Restarted : GaveUp)?.Invoke(web);
    }
}
