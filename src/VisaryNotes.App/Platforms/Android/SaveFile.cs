using Android.App;
using Android.Content;

namespace VisaryNotes.App.Platforms.Android;

/// <summary>Android's own "save as" page: the user chooses the folder, and the app needs no storage permission.</summary>
public static class SaveFile
{
    private const int Request = 0x5653;
    private static TaskCompletionSource<global::Android.Net.Uri?>? _waiting;

    public static async Task<Stream?> CreateAsync(string name, string mimeType)
    {
        if (Platform.CurrentActivity is not { } activity)
            return null;
        _waiting?.TrySetResult(null);
        var waiting = _waiting = new TaskCompletionSource<global::Android.Net.Uri?>();
        var intent = new Intent(Intent.ActionCreateDocument).AddCategory(Intent.CategoryOpenable)!.SetType(mimeType)!.PutExtra(Intent.ExtraTitle, name)!;
        activity.StartActivityForResult(intent, Request);
        return await waiting.Task is { } uri ? activity.ContentResolver!.OpenOutputStream(uri, "wt") : null;
    }

    internal static void OnResult(int request, Result result, Intent? data)
    {
        if (request == Request)
            _waiting?.TrySetResult(result == Result.Ok ? data?.Data : null);
    }
}
