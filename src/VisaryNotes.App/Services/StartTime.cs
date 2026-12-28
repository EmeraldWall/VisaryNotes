namespace VisaryNotes.App.Services;

/// <summary>How long the app took from the tap on its icon to its first page, shown in Settings. It is not stored or sent.</summary>
public static class StartTime
{
    public static TimeSpan? Taken { get; private set; }

    private static bool _marked;

    /// <summary>Called when the Library has shown its list. Only the first call after a start counts.</summary>
    public static void Mark()
    {
#if ANDROID
        // A process that a reminder or a widget started earlier says nothing about opening the app.
        var taken = TimeSpan.FromMilliseconds(Android.OS.SystemClock.ElapsedRealtime() - Android.OS.Process.StartElapsedRealtime);
        if (!_marked && taken < TimeSpan.FromMinutes(1))
            Taken = taken;
        _marked = true;
#endif
    }
}
